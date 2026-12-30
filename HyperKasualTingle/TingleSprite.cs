using System;
using System.Collections.Generic;
using Triforge.Api;

namespace HyperKasualTingle;

internal enum TingleState { Flyby, Popped, Falling, Landing, GroundIdle, Departure }
internal enum TingleOutcome { None, Ignored, ShotDown, Purchased, Broke }

/// <summary>One encounter's flight plan + state machine, filled in by the
/// director at spawn and flown by <see cref="TingleType.Update"/>.
/// World pixels; the sprite's body top-left is (X, Y), feet at Y+16,
/// pictures anchored by feet and raised by Z.</summary>
internal sealed class Flight
{
    public double X, Y;          // body top-left, subpixel
    public double BaseY;         // cruise line before wander
    public double Speed;         // px/frame, signed by Dir
    public int Dir;              // +1 rightward, -1 leftward
    public double EndX;          // despawn past this x (flyby)
    public double CenterX;       // hover column (screen center at spawn)
    public int Age;              // frames flown (flyby anim clock)
    public int HoverLeft;        // frames of hover remaining (0 = not hovering)
    public bool Hovered;         // the one hover already happened
    public bool Done;            // encounter over; director despawns + cooldown
    public TingleOutcome Outcome = TingleOutcome.None;
    public bool Spotted;         // balloon center has entered the view (achievement)
    public bool Debug;           // summoned via Debug Spawn (no achievements/cooldown)
    public AreaId SpawnArea;

    // Phase 2 state machine.
    public TingleState State = TingleState.Flyby;
    public int StateAge;         // frames in current state
    public double TargetX, TargetY;  // landing steer target (body top-left)
    public bool HasTarget;
    public bool Sheepish;        // re-inflate departure (no safe landing)
    public int GroundLeft;       // ground timer frames (60 s, pauses near Link)
    public int IdleLeft;         // frames to next idle-life action
    public int IdleKind = -1;    // 0 hop, 1 dance spin, 2 map-check; -1 none
    public int IdleAge;
    public int FlinchLeft;       // flinch anim frames remaining
    public int FlinchLockout;    // 10 s between sword/bomb flinches
    public int DepartDir;        // drift direction after rising

    // Phase 3 talk/shop (driven by the mod class).
    public bool Talking;         // dialogue/shop open: ground timer/distance paused
    public int Talks;            // talks this grounding (talk-spam line)
    public bool Bought;          // bought a map this grounding
    public bool Broke;           // tried to buy without 100 rupees
    public int DanceLeft;        // dance anim frames (greeting/thanks/farewell)
}

/// <summary>
/// Tingle on his balloon (phase 3: talk + map shop). A person,
/// harmless, never damaged: only Link's arrows pop the balloon (ancilla
/// poll, with the Damaging event as fallback); sword can't reach him
/// airborne and only makes him flinch+squawk grounded. Grounded he is
/// talkable (TellAction); dialogue/shop live in the mod class. Art: fan sheet by CuccoDominatePigs,
/// sliced as-is (ArtData).
/// </summary>
internal sealed class TingleType : ModSpriteType
{
    public override string Id => "Tingle";
    public override ActorKind Kind => ActorKind.Npc;
    public override int ContactDamage => 0;
    public override int Health => 99;
    // Type-level Untouchable stays FALSE: that flag makes projectiles pass
    // through (sprite_ignore_projectile) and arrows must reach him. The
    // instance flag (sword/hammer pass through) is set while airborne.
    public override bool StaysOffScreen => true;   // enters from off-screen

    public Flight Flight;                          // set by the director before Spawn returns
    public static Action<string> LogSink;
    private readonly List<(double X, double Y, int Age)> _sparkles = new();
    private readonly Random _rng = new();

    private static readonly Box BalloonBody = new(-6, -22, 28, 36); // balloon+Tingle, raised by Z
    private static readonly Box GroundBody = new(-2, -4, 20, 20);

    public override void OnSpawn(Sprite sprite)
    {
        sprite.AlwaysActive = true;
        sprite.Harmless = true;
        sprite.NotAnEnemy = true;
        sprite.IgnoresFloor = true;
        sprite.HasShadow = false;   // custom altitude/sun/weather shadow in Draw
        sprite.DrawPriority = 3;    // scenery priority; airborne art uses DrawWorldInFront (above Link/sprites), grounded uses DrawWorldStanding (foot-sorted)
        sprite.Untouchable = true;  // airborne: sword/hammer pass through
        sprite.Body = BalloonBody;
        if (Flight != null)
        {
            sprite.X = (int)Math.Round(Flight.X);
            sprite.Y = (int)Math.Round(Flight.Y);
            sprite.Z = 48;
        }
    }

    private static void Log(string s) => LogSink?.Invoke(s);
    private static void Sfx(SoundEffect e) => Game.Sound.PlayEffect(e);

    /// <summary>Balloon box in world pixels (picture position), for arrow tests.</summary>
    private static Box BalloonBox(Flight f, Sprite sprite) =>
        new((int)Math.Round(f.X) - 6, (int)Math.Round(f.Y) - sprite.Z - 22, 28, 36);

    /// <summary>Arrow hit (either route): pop the balloon. Airborne states only.</summary>
    public void PopBalloon(Sprite sprite, string route)
    {
        var f = Flight;
        if (f == null || f.State is not (TingleState.Flyby or TingleState.Departure)) return;
        f.State = TingleState.Popped;
        f.StateAge = 0;
        f.HoverLeft = 0;
        f.Sheepish = false;
        sprite.Body = GroundBody;
        sprite.VelocityZ = 0;
        Sfx(SoundEffect.Pop);
        Puff(f); Puff(f);
        FindLanding(sprite, f);
        Log($"Tingle shot down via {route} at ({(int)f.X},{(int)f.Y}) Z={sprite.Z} " +
            $"landing target {(f.HasTarget ? $"({(int)f.TargetX},{(int)f.TargetY})" : "none (re-inflate)")} debug={f.Debug}");
    }

    /// <summary>Grounded sword/bomb flinch: squawk + hop, no damage, 10 s lockout.</summary>
    public void Flinch(Flight f)
    {
        if (f.State != TingleState.GroundIdle || f.FlinchLockout > 0 || f.Talking) return;
        f.FlinchLeft = 20;
        f.FlinchLockout = 600;
        Sfx(SoundEffect.Cucco);
        Log("Tingle flinched (grounded sword/bomb)");
        if (Game.World.IsPlaying)
            Game.Texts.Show("Eek! Tingle is delicate! Maps, not violence!");
    }

    /// <summary>Start the dance (greeting / buy thanks / farewell).</summary>
    public void Dance(Flight f, int frames = 90, bool chime = true)
    {
        f.DanceLeft = frames;
        if (chime) Sfx(SoundEffect.Chime);
    }

    /// <summary>Nearest standable landing spot: searched outward, so a spot
    /// within 3 tiles wins; dense forest/water expands the search to 5 tiles.
    /// CanStandAt excludes tree trunk/canopy solids, deep water and pits.</summary>
    private static void FindLanding(Sprite sprite, Flight f)
    {
        f.HasTarget = false;
        if (sprite.CanStandAt((int)Math.Round(f.X), (int)Math.Round(f.Y)))
        {
            f.TargetX = f.X; f.TargetY = f.Y; f.HasTarget = true; return;
        }
        double best = double.MaxValue;
        for (int r = 8; r <= 80; r += 8)
        {
            for (int a = 0; a < 16; a++)
            {
                double ang = a * Math.PI / 8;
                int cx = (int)Math.Round(f.X + Math.Cos(ang) * r);
                int cy = (int)Math.Round(f.Y + Math.Sin(ang) * r);
                if (!sprite.CanStandAt(cx, cy)) continue;
                double d = (cx - f.X) * (cx - f.X) + (cy - f.Y) * (cy - f.Y);
                if (d < best) { best = d; f.TargetX = cx; f.TargetY = cy; f.HasTarget = true; }
            }
            if (f.HasTarget) return;   // nearest ring with a spot wins
        }
    }

    public override void Update(Sprite sprite)
    {
        var f = Flight;
        if (f == null || f.Done) return;
        f.StateAge++;
        if (f.FlinchLockout > 0) f.FlinchLockout--;
        if (f.FlinchLeft > 0) f.FlinchLeft--;

        switch (f.State)
        {
            case TingleState.Flyby: UpdateFlyby(sprite, f); break;
            case TingleState.Popped: UpdatePopped(sprite, f); break;
            case TingleState.Falling: UpdateFalling(sprite, f); break;
            case TingleState.Landing: UpdateLanding(sprite, f); break;
            case TingleState.GroundIdle: UpdateGround(sprite, f); break;
            case TingleState.Departure: UpdateDeparture(sprite, f); break;
        }

        for (int i = _sparkles.Count - 1; i >= 0; i--)
        {
            var s = _sparkles[i];
            s.Age++;
            s.Y += 0.3;                       // falls slowly
            if (s.Age >= 30) _sparkles.RemoveAt(i);
            else _sparkles[i] = s;
        }
    }

    /// <summary>Route B: poll Link's arrow ancillas against the balloon box.
    /// Instant (the Damaging event lands ~8 frames later via the hit timer),
    /// consumes the arrow, covers silver arrows (same ancilla). Enemy shots
    /// are projectiles, not ancillas, so they can never pop him.</summary>
    private void PollArrows(Sprite sprite, Flight f)
    {
        var box = BalloonBox(f, sprite);
        foreach (var arrow in Game.Actors.Ancillas.OfType(AncillaId.Arrow))
        {
            if (!arrow.HitBox.Overlaps(box)) continue;
            arrow.Remove();                   // stuck in the balloon: consumed
            PopBalloon(sprite, "ancilla poll");
            return;
        }
    }

    private void UpdateFlyby(Sprite sprite, Flight f)
    {
        PollArrows(sprite, f);
        if (f.State != TingleState.Flyby) return;
        f.Age++;

        if (f.HoverLeft > 0)
        {
            f.HoverLeft--;
        }
        else
        {
            double nextX = f.X + f.Speed;
            // The one mid-screen hover: stop at the center column for 2.5 s.
            if (!f.Hovered && (f.Dir > 0 ? f.X < f.CenterX && nextX >= f.CenterX
                                         : f.X > f.CenterX && nextX <= f.CenterX))
            {
                f.X = f.CenterX;
                f.Hovered = true;
                f.HoverLeft = 150;
                Puff(f);
            }
            else
            {
                f.X = nextX;
            }
        }

        // Gentle Y wander so the path never looks ruled.
        f.Y = f.BaseY + Math.Sin(f.Age / 140.0) * 12;
        sprite.X = (int)Math.Round(f.X);
        sprite.Y = (int)Math.Round(f.Y);
        // Sine bob on Z: cruise 48 +- 5, period ~2.4 s.
        sprite.Z = 48 + (int)Math.Round(Math.Sin(f.Age / 23.0) * 5);

        if (f.Age % 20 == 0) Puff(f);         // sparkle trail

        if (f.Dir > 0 ? f.X > f.EndX : f.X < f.EndX)
        {
            f.Done = true;
            f.Outcome = TingleOutcome.Ignored;
        }
    }

    private void SteerTowardTarget(Flight f)
    {
        if (!f.HasTarget) return;
        double dx = f.TargetX - f.X, dy = f.TargetY - f.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 0.5) return;
        double step = Math.Min(2.0, dist / 24.0 + 0.2);   // flailing drift, not homing
        f.X += dx / dist * step;
        f.Y += dy / dist * step;
    }

    private void UpdatePopped(Sprite sprite, Flight f)
    {
        // Remove any arrow the engine lodged in him (Route A path) so it
        // doesn't ride him down.
        var box = new Box(sprite.X - 8, sprite.Y - sprite.Z - 24, 32, 40);
        foreach (var lodged in Game.Actors.Ancillas.OfType(AncillaId.ArrowInTheWall))
            if (lodged.HitBox.Overlaps(box)) lodged.Remove();

        SteerTowardTarget(f);
        sprite.X = (int)Math.Round(f.X);
        sprite.Y = (int)Math.Round(f.Y);
        if (f.StateAge >= 12)
        {
            f.State = TingleState.Falling;
            f.StateAge = 0;
            sprite.VelocityZ = 8;             // tiny upward toss, then gravity
            Sfx(SoundEffect.Fall);
        }
    }

    private void UpdateFalling(Sprite sprite, Flight f)
    {
        SteerTowardTarget(f);
        sprite.X = (int)Math.Round(f.X);
        sprite.Y = (int)Math.Round(f.Y);
        sprite.MoveZ();                       // engine gravity, lands at Z=0
        if (sprite.Z > 0) return;

        sprite.Z = 0;
        // Fell short of the target: crash-slide the last few pixels if the
        // target is close; otherwise the spot itself must be standable.
        if (!sprite.CanStandAt(sprite.X, sprite.Y) && f.HasTarget
            && Math.Abs(f.TargetX - f.X) <= 20 && Math.Abs(f.TargetY - f.Y) <= 20)
        {
            f.X = f.TargetX; f.Y = f.TargetY;
            sprite.X = (int)Math.Round(f.X);
            sprite.Y = (int)Math.Round(f.Y);
        }
        if (sprite.CanStandAt(sprite.X, sprite.Y))
        {
            f.State = TingleState.Landing;
            f.StateAge = 0;
            Sfx(SoundEffect.Land);
            _sparkles.Add((f.X + 2, f.Y + 4, 10));   // dust puff
            Log($"Tingle landed at ({sprite.X},{sprite.Y})");
        }
        else
        {
            // Water/pit/dense canopy despite steering: comedy re-inflate.
            f.Sheepish = true;
            Log($"Tingle could not land at ({sprite.X},{sprite.Y}): re-inflating");
            StartDeparture(sprite, f);
            if (Game.World.IsPlaying && LinkDistance(f) <= 96)
                Game.Texts.Show("Tingle meant to do that!");
        }
    }

    private void UpdateLanding(Sprite sprite, Flight f)
    {
        if (f.StateAge < 6) return;           // squash
        f.State = TingleState.GroundIdle;
        f.StateAge = 0;
        f.GroundLeft = 60 * 60;               // fixed 60 s (Ground Time setting: phase 4)
        f.IdleLeft = 240 + _rng.Next(181);    // first idle action in 4-7 s
        f.IdleKind = -1;
        sprite.Untouchable = false;           // grounded: sword/bomb can flinch him
        sprite.IgnoresFloor = false;
    }

    private double LinkDistance(Flight f)
    {
        double dx = Game.Link.X + 8 - (f.X + 8);
        double dy = Game.Link.Y + 8 - (f.Y + 8);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private void UpdateGround(Sprite sprite, Flight f)
    {
        sprite.X = (int)Math.Round(f.X);
        sprite.Y = (int)Math.Round(f.Y);
        sprite.Z = 0;
        // Sword/hammer hits register (Damaging cancels damage, flinch+squawk).
        // Touch itself is harmless; he is not liftable. Talk: below.
        sprite.CheckHitByLink();

        double dist = LinkDistance(f);
        if (f.Talking) return;                // dialogue/shop: he waits
        // Talk prompt: Link close and facing him -> A talks (mod class
        // listens on Input.Read and consumes the press).
        if (dist <= 30 && Game.World.IsPlaying && FacingTingle(f))
            Game.Link.TellAction(LinkAction.Talk, sprite);
        if (dist > 160)                       // Link walked >10 tiles away
        {
            StartDeparture(sprite, f);
            return;
        }
        if (dist > 48 && --f.GroundLeft <= 0) // timer pauses while Link is near
        {
            StartDeparture(sprite, f);
            return;
        }

        if (f.IdleKind >= 0)
        {
            f.IdleAge++;
            int len = f.IdleKind == 0 ? 18 : f.IdleKind == 1 ? 30 : 36;
            if (f.IdleAge >= len) { f.IdleKind = -1; f.IdleLeft = 240 + _rng.Next(181); }
        }
        else if (--f.IdleLeft <= 0)
        {
            f.IdleKind = _rng.Next(3);
            f.IdleAge = 0;
            if (f.IdleKind == 1) Sfx(SoundEffect.Chime);          // dance spin
            if (f.IdleKind == 2) _sparkles.Add((f.X + 2, f.Y - 8, 0)); // map-check sparkle
        }
    }

    private static bool FacingTingle(Flight f)
    {
        double dx = f.X - Game.Link.X, dy = f.Y - Game.Link.Y;
        return Math.Abs(dx) >= Math.Abs(dy)
            ? Game.Link.Facing == (dx >= 0 ? Facing.Right : Facing.Left)
            : Game.Link.Facing == (dy >= 0 ? Facing.Down : Facing.Up);
    }

    public void StartDeparture(Sprite sprite, Flight f)
    {
        f.State = TingleState.Departure;
        f.StateAge = 0;
        f.IdleKind = -1;
        sprite.Untouchable = true;            // airborne again: sword passes through
        sprite.IgnoresFloor = true;
        sprite.Body = BalloonBody;
        var view = Game.World.View;
        f.DepartDir = f.X + 8 < view.X + view.Width / 2.0 ? -1 : 1;  // nearest edge
        Sfx(SoundEffect.Warp);
        Puff(f);
        Log($"Tingle departing (sheepish={f.Sheepish})");
    }

    private void UpdateDeparture(Sprite sprite, Flight f)
    {
        PollArrows(sprite, f);                // shootable during rise and drift
        if (f.State != TingleState.Departure) return;

        if (f.StateAge <= 72)                 // rise to cruise over ~1.2 s
        {
            double t = f.StateAge / 72.0;
            sprite.Z = (int)Math.Round(48 * (1 - (1 - t) * (1 - t)));  // ease-out
        }
        else
        {
            f.X += 1.4 * f.DepartDir;
            sprite.Z = 48 + (int)Math.Round(Math.Sin(f.StateAge / 23.0) * 5);
            if (f.StateAge % 20 == 0) Puff(f);
            var view = Game.World.View;
            if (f.X < view.X - 64 || f.X > view.X + view.Width + 64)
            {
                f.Done = true;
                f.Outcome = TingleOutcome.ShotDown;
                return;
            }
        }
        sprite.X = (int)Math.Round(f.X);
        sprite.Y = (int)Math.Round(f.Y);
    }

    private void Puff(Flight f) =>
        _sparkles.Add((f.X + 2, f.Y - 34, 0));   // at the balloon

    public override void Draw(Sprite sprite)
    {
        var f = Flight;
        if (f == null) return;
        DrawHoverShadow(sprite);

        foreach (var s in _sparkles)
        {
            double opacity = 1.0 - s.Age / 30.0;
            Game.Graphics.DrawWorld(ArtData.Burst, 0, s.X - 16, s.Y - 12,
                new PictureStyle { Opacity = opacity, Priority = 3 });
        }

        int feetX = sprite.X + 8;
        int feetY = sprite.Y + 16 - sprite.Z;
        switch (f.State)
        {
            case TingleState.Flyby:
            {
                int frame; bool flip;
                if (f.HoverLeft > 0)
                {
                    int[] seq = { 3, 4, 5, 4 };   // front holding-map ping-pong
                    frame = seq[f.Age / 14 % seq.Length];
                    flip = false;
                }
                else
                {
                    frame = 6 + f.Age / 10 % 4;    // side bob cycle; sheet faces left
                    flip = f.Dir > 0;
                }
                Game.Graphics.DrawWorldInFront(ArtData.Balloon, frame, feetX - 16, feetY - 40, 3, flip);
                break;
            }
            case TingleState.Popped:
            {
                // Burst at the balloon, arms-out Tingle where he hung.
                int burst = f.StateAge < 6 ? 1 : 2;
                Game.Graphics.DrawWorldInFront(ArtData.Burst, burst, feetX - 16, feetY - 40, 3, false);
                Game.Graphics.DrawWorldInFront(ArtData.Standing, 6, feetX - 12, feetY - 24, 3, false);
                break;
            }
            case TingleState.Falling:
            {
                bool flip = f.StateAge / 6 % 2 == 0;   // wobble
                Game.Graphics.DrawWorldInFront(ArtData.Standing, 6 + f.StateAge / 8 % 3,
                    feetX - 12, feetY - 24, 3, flip);
                break;
            }
            case TingleState.Landing:
                Game.Graphics.DrawWorldStanding(ArtData.Standing, 12, feetX - 12, feetY - 24 + 2, feetY, 2, false);
                break;
            case TingleState.GroundIdle:
                DrawGround(sprite, f, feetX, feetY);
                break;
            case TingleState.Departure:
            {
                if (f.StateAge <= 72)
                {
                    int frame = 10 + f.StateAge / 12 % 2;  // front arms-out balloon
                    Game.Graphics.DrawWorldInFront(ArtData.Balloon, frame, feetX - 16, feetY - 40, 3, false);
                }
                else
                {
                    int frame = 6 + f.StateAge / 10 % 4;
                    Game.Graphics.DrawWorldInFront(ArtData.Balloon, frame, feetX - 16, feetY - 40, 3, f.DepartDir > 0);
                }
                break;
            }
        }
    }

    private void DrawGround(Sprite sprite, Flight f, int feetX, int feetY)
    {
        // Scripted dance (greeting/thanks/farewell) overrides idle life.
        // Counted here because Draw runs while a text box pauses Update.
        if (f.DanceLeft > 0)
        {
            int age = 90 - f.DanceLeft--;
            int[] seq = { 0, 1, 2, 1 };
            int danceFrame = seq[age / 8 % seq.Length];
            int hop = (int)Math.Round(Math.Abs(Math.Sin(age / 9.0)) * 5);
            Game.Graphics.DrawWorldStanding(ArtData.Dance, danceFrame, feetX - 16, feetY - 32 - hop, feetY, 2, danceFrame == 0);
            return;
        }
        // Flinch hop overrides idle life.
        if (f.FlinchLeft > 0)
        {
            int hop = (int)Math.Round(Math.Sin((20 - f.FlinchLeft) / 20.0 * Math.PI) * 8);
            Game.Graphics.DrawWorldStanding(ArtData.Standing, 6 + (20 - f.FlinchLeft) / 7 % 3,
                feetX - 12, feetY - 24 - hop, feetY, 2, false);
            return;
        }
        if (f.IdleKind == 0)                  // small hop
        {
            int hop = (int)Math.Round(Math.Sin(f.IdleAge / 18.0 * Math.PI) * 8);
            Game.Graphics.DrawWorldStanding(ArtData.Standing, 12, feetX - 12, feetY - 24 - hop, feetY, 2, false);
            return;
        }
        if (f.IdleKind == 1)                  // dance spin with sparkles
        {
            int[] seq = { 0, 1, 2, 1 };
            int danceFrame = seq[f.IdleAge / 8 % seq.Length];
            Game.Graphics.DrawWorldStanding(ArtData.Dance, danceFrame, feetX - 16, feetY - 32, feetY, 2, danceFrame == 0);
            return;
        }
        if (f.IdleKind == 2)                  // map-check
        {
            Game.Graphics.DrawWorldStanding(ArtData.Standing, 0, feetX - 12, feetY - 24, feetY, 2, false);
            return;
        }
        // Face Link: front / back / side by relative position.
        double dx = Game.Link.X - f.X, dy = Game.Link.Y - f.Y;
        int frame; bool flip = false;
        if (Math.Abs(dy) >= Math.Abs(dx))
            frame = dy >= 0 ? 1 : 10;         // front holding-map / back
        else
        {
            frame = 9;                        // side; sheet faces left
            flip = dx > 0;
        }
        Game.Graphics.DrawWorldStanding(ArtData.Standing, frame, feetX - 12, feetY - 24, feetY, 2, flip);
    }

    // Soft round shadow, generated once (32x12, radial alpha falloff).
    private static ModImage _shadow;
    private static ModImage ShadowImage
    {
        get
        {
            if (_shadow != null) return _shadow;
            var px = new uint[32 * 12];
            for (int y = 0; y < 12; y++)
                for (int x = 0; x < 32; x++)
                {
                    double dx = (x - 15.5) / 15.5, dy = (y - 5.5) / 5.5;
                    double d = dx * dx + dy * dy;
                    if (d >= 1) continue;
                    double a = (1 - d) * (1 - d);          // soft edge
                    px[y * 32 + x] = ((uint)(a * 255) << 24) | 0x00101018;
                }
            return _shadow = new ModImage(32, 12, px);
        }
    }

    /// <summary>
    /// Ground shadow that sells the hover. The engine's DrawShadow is a fixed
    /// 12x5 ellipse ignoring altitude, sun and weather (verified in source),
    /// so this draws our own: anchored to the ground plane under the body
    /// (never rises with Z — over trees it stays on the ground), offset away
    /// from the sun by Game.Time (driven by Living World when present; 8:00
    /// fixed daylight without it), stretched and faded at low sun, larger/
    /// softer/fainter as Z rises, faded by night and rain via
    /// Game.Time/Game.Weather. As he falls the pool shrinks and darkens
    /// under him, which reads as the landing spot.
    /// </summary>
    internal static void DrawHoverShadow(Sprite sprite)
    {
        double gx = sprite.X + 8, gy = sprite.Y + 15;      // ground point
        double z = sprite.Z;

        var time = Game.Time;
        double sunrise = time.Sunrise, sunset = Math.Max(sunrise + 1, time.Sunset);
        double t = (time.Hour - sunrise) / (sunset - sunrise);   // 0 dawn .. 1 dusk
        bool day = t > 0 && t < 1;
        double elev = day ? Math.Sin(Math.PI * Math.Clamp(t, 0, 1)) : 0;  // sun height
        double offsetX = day ? -(1 - 2 * t) * (6 + z * 0.38) : 6;
        double offsetY = day ? (1 - elev) * 3 : 2;

        double alpha = 0.46 * (0.30 + 0.70 * elev);              // low sun = faint
        alpha *= 1 - 0.78 * Math.Clamp(time.Darkness, 0, 1);     // night: barely there
        if (Game.World.IsDarkWorld) alpha *= 0.6;
        alpha *= Game.Weather.Here switch                        // overcast sky, soft shadow
        {
            WeatherKind.Clear => 1.0,
            WeatherKind.Cloudy => 0.65,
            WeatherKind.Snow => 0.55,
            WeatherKind.Rain => 0.35,
            WeatherKind.Fog => 0.30,
            WeatherKind.Storm => 0.25,
            WeatherKind.Blizzard => 0.25,
            _ => 1.0,
        };
        double scale = 0.62 + z / 120.0;                         // ~1.02 at cruise Z=48
        alpha *= Math.Clamp(1.18 - z / 160.0, 0.6, 1.0);
        if (alpha < 0.02) return;

        Game.Graphics.DrawWorld(ShadowImage, 0,
            gx + offsetX - 16, gy + offsetY - 6,
            new PictureStyle
            {
                Opacity = Math.Clamp(alpha, 0, 1),
                Scale = scale,
                ScaleX = 1 + (1 - elev) * 0.9,                  // stretched at low sun
                Priority = 1,                                    // ground layer
            });
    }
}
