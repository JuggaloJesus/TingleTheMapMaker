using System;
using System.Collections.Generic;
using Triforge.Api;

namespace HyperKasualTingle;

/// <summary>2P Tingle (v0.4.0): a second player flies Tingle on the same
/// keyboard (numpad and/or IJKL; two controllers on one PC are an engine
/// limit — every pad merges into P1). He drops real bombs: the fall is
/// drawn by the mod, then the game's own bomb (Game.Effects.PlaceBomb)
/// is swapped in at the landing spot, so fuse, explosion, wall-cracking
/// and friendly fire are all native. Teleporting a live bomb mid-air was
/// rejected from source reading: the bomb's gravity/bounce path needs
/// internal lift state (ancilla_L) the API does not expose, so a bomb
/// teleported to balloon height would hang and explode in the air.</summary>
internal enum CompanionState { Joining, Active, Leaving }

internal sealed class FallingBomb
{
    public double X, Y;        // ground target (center), world px
    public double Z;           // height above ground
    public double Vz;          // fall speed, px/frame
    public int Cost;           // rupees paid (refunded if the swap fails)
    public int Retries;        // PlaceBomb retries at landing (Link busy)
}

internal sealed class Companion
{
    public double X, Y;        // body top-left, subpixel (feet at Y+16)
    public double Vx, Vy;
    public int Age;
    public CompanionState State = CompanionState.Joining;
    public int StateAge;
    public int FacingX = 1;    // last horizontal facing (sheet faces left)
    public bool Moving;
    public int DanceLeft;
    public int CooldownLeft;   // bomb cooldown frames
    public bool BombReady = true;   // reticle color (cooldown + funds)
    public readonly List<FallingBomb> Falling = new();
    public readonly List<Ancilla> Placed = new();   // live swapped-in bombs
    public readonly List<(double X, double Y, int Age)> Sparkles = new();
}

internal sealed class CompanionType : ModSpriteType
{
    public override string Id => "Tingle2P";
    public override ActorKind Kind => ActorKind.Npc;
    public override int ContactDamage => 0;
    public override int Health => 99;
    public override bool StaysOffScreen => true;

    public Companion C;        // set by the mod before Spawn returns

    private static readonly Box BalloonBody = new(-6, -22, 28, 36);

    public override void OnSpawn(Sprite sprite)
    {
        sprite.AlwaysActive = true;
        sprite.Harmless = true;
        sprite.NotAnEnemy = true;
        sprite.IgnoresFloor = true;
        sprite.HasShadow = false;   // custom shadow, same as NPC Tingle
        sprite.DrawPriority = 3;
        sprite.Untouchable = true;  // P1's sword/arrows can't pop P2
        sprite.Body = BalloonBody;
        if (C != null)
        {
            sprite.X = (int)Math.Round(C.X);
            sprite.Y = (int)Math.Round(C.Y);
            sprite.Z = 0;
        }
    }

    // Movement/input live in the mod class (Frame.Ended); nothing here.
    public override void Update(Sprite sprite) { }

    public override void Draw(Sprite sprite)
    {
        var c = C;
        if (c == null) return;
        TingleType.DrawHoverShadow(sprite);
        DrawReticle(sprite, c);
        DrawFallingBombs(c);

        foreach (var s in c.Sparkles)
            Game.Graphics.DrawWorld(ArtData.Burst, 0, s.X - 16, s.Y - 12,
                new PictureStyle { Opacity = 1.0 - s.Age / 30.0, Priority = 3 });

        int feetX = sprite.X + 8;
        int feetY = sprite.Y + 16 - sprite.Z;
        if (c.DanceLeft > 0 && c.State == CompanionState.Active)
        {
            int age = 90 - c.DanceLeft;
            int[] seq = { 0, 1, 2, 1 };
            int frame = seq[age / 8 % seq.Length];
            int hop = (int)Math.Round(Math.Abs(Math.Sin(age / 9.0)) * 5);
            Game.Graphics.DrawWorldInFront(ArtData.Dance, frame, feetX - 16, feetY - 32 - hop, 3, frame == 0);
            return;
        }
        int balloonFrame; bool flip = false;
        if (c.State != CompanionState.Active)
        {
            balloonFrame = 10 + c.StateAge / 12 % 2;       // arms-out inflate/depart
        }
        else if (c.Moving)
        {
            balloonFrame = 6 + c.Age / 10 % 4;             // side bob cycle
            flip = c.FacingX > 0;
        }
        else
        {
            int[] seq = { 3, 4, 5, 4 };                    // front holding-map
            balloonFrame = seq[c.Age / 14 % seq.Length];
        }
        Game.Graphics.DrawWorldInFront(ArtData.Balloon, balloonFrame, feetX - 16, feetY - 40, 3, flip);
    }

    // Ground aim reticle under the balloon: where a dropped bomb lands.
    // Gold when a drop is ready, dim red on cooldown / can't afford.
    private static ModImage _reticleGold, _reticleRed;
    private static ModImage Reticle(bool ready)
    {
        if (ready && _reticleGold != null) return _reticleGold;
        if (!ready && _reticleRed != null) return _reticleRed;
        var px = new uint[28 * 14];
        uint color = ready ? 0xFFFFC838 : 0xFFB04038;
        for (int y = 0; y < 14; y++)
            for (int x = 0; x < 28; x++)
            {
                double dx = (x - 13.5) / 13.5, dy = (y - 6.5) / 6.5;
                double d = Math.Sqrt(dx * dx + dy * dy);
                bool ring = d is > 0.78 and < 1.0;
                bool tick = (Math.Abs(x - 13.5) < 1.5 && (y < 3 || y > 10))
                         || (Math.Abs(y - 6.5) < 1.5 && (x < 3 || x > 24));
                if (ring || tick) px[y * 28 + x] = color;
            }
        var img = new ModImage(28, 14, px);
        if (ready) _reticleGold = img; else _reticleRed = img;
        return img;
    }

    private static void DrawReticle(Sprite sprite, Companion c)
    {
        if (c.State != CompanionState.Active) return;
        double pulse = 0.65 + 0.35 * Math.Sin(c.Age / 9.0);
        Game.Graphics.DrawWorld(Reticle(c.BombReady), 0,
            sprite.X + 8 - 14, sprite.Y + 15 - 7,
            new PictureStyle { Opacity = pulse, Priority = 1 });
    }

    // The falling bomb: the game's own bomb picture (ReceiptIcon, runtime
    // from the player's game data, catalogue-clean), code-drawn fallback.
    private static ModImage _bombIcon;
    private static bool _bombTried;
    private static ModImage BombIcon()
    {
        if (_bombTried) return _bombIcon;
        _bombTried = true;
        try
        {
            var icon = Game.Items.ReceiptIcon(ReceiptId.Bomb);
            if (icon != null)
                _bombIcon = icon.Width == 16 && icon.Height == 16 ? icon
                    : ModImage.Compose(16, 16,
                        (icon, 0, 0, icon.Width, icon.Height,
                         (16 - icon.Width) / 2, (16 - icon.Height) / 2, false, false));
        }
        catch { _bombIcon = null; }
        if (_bombIcon == null)
        {
            var px = new uint[16 * 16];
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                {
                    double dx = x - 7.5, dy = y - 9.5;
                    if (dx * dx + dy * dy < 30) px[y * 16 + x] = 0xFF282838;
                    if (x is 7 or 8 && y is >= 1 and <= 4) px[y * 16 + x] = 0xFFC8A040;
                    if (x == 5 && y == 7) px[y * 16 + x] = 0xFF9098B0;
                }
            _bombIcon = new ModImage(16, 16, px);
        }
        return _bombIcon;
    }

    private static void DrawFallingBombs(Companion c)
    {
        foreach (var b in c.Falling)
            Game.Graphics.DrawWorldInFront(BombIcon(), 0,
                (int)Math.Round(b.X) - 8, (int)Math.Round(b.Y) - 8 - (int)Math.Round(b.Z),
                3, false);
    }
}
