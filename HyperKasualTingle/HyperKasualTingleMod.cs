using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Triforge.Presentation.Ui;
using Triforge.Api;

namespace HyperKasualTingle;

/// <summary>
/// Tingle the Map Seller, phase 3 (talk + map shop + memory) + v0.2.0 fog of war / story spawns + v0.3.0 Tingle's Wares store screen: Maple-style
/// random balloon flybys; shoot him down with an arrow, talk to him, and
/// he sells any dungeon map Link does not have for 100 rupees (PLAN.md).
/// Sprite art: fan sheet by CuccoDominatePigs, used as-is; private
/// playtest build, catalogue release needs the artist's permission.
/// </summary>
public sealed class HyperKasualTingleMod : Mod
{
    public override string Id => "HyperKasualTingle";
    public override string Name => "Tingle the Map Seller";
    public override Version Version => new(0, 5, 0);
    public override string Author => "Hyper Kasual Ent.";
    public override string Description =>
        "Tingle drifts over Hyrule on his balloon, Maple-style. Shoot him down with an arrow, " +
        "talk to him, and he will sell you any dungeon map you do not have for 100 rupees. " +
        "The world map is fogged until you explore it; his maps clear the fog around each dungeon. " +
        "Buy the Tingle Tuner from him and a second player can fly him on the same keyboard, dropping bombs. " +
        "Tingle Sprite Art By CuccoDominatePigs.";

    public override void LoadServer(ModServer server) { }

    private ModContext _ctx;
    private Settings _settings;
    private TingleType _type;
    private Sprite _tingle;
    private CompanionType _companionType;
    private Sprite _companionSprite;
    private Companion _companion;
    private bool _p2Joined;                 // P2 wants in (survives sprite loss)
    private HashSet<Keys> _prevKeys = new();
    private string _hudNote;
    private int _hudNoteLeft;
    private bool _joinHintShown;
    private ModAchievement _spotted;
    private ModAchievement _watcher;
    private readonly Random _rng = new();

    // Director state (session only, never saved — PLAN.md section 1).
    private int _failedRolls;
    private int _cooldownFrames;     // outdoor-play frames before next roll
    private int _roamFrames;         // outdoor frames in current area since last roll
    private int _playingFrames;      // consecutive IsPlaying frames (spawn delay)
    private bool _rollPending;       // an area-entry roll waiting out the delay
    private bool _firstPending;      // guaranteed first flyby waiting out the delay
    private int _notPlayingFrames;   // sustained !IsPlaying while airborne (flee)

    private const int Fps = 60;
    private const int MapPrice = 100;
    private const int TunerPrice = 200;
    private ModItemType _tunerItem;
    private int _tunerNoteCooldown;

    // Talk/shop sequencing (phase 3).
    private int _textsAwaiting;        // our text boxes still to close
    private Action _afterTexts;        // run when they have all closed
    private int _lastGreeting = -1;    // rotation: never repeat the last

    // Story order for the shop stock (PLAN.md section 6).
    private static readonly DungeonId[] StoryOrder =
    {
        DungeonId.HyruleCastle, DungeonId.EasternPalace, DungeonId.DesertPalace,
        DungeonId.TowerOfHera, DungeonId.AgahnimsTower, DungeonId.PalaceOfDarkness,
        DungeonId.SwampPalace, DungeonId.SkullWoods, DungeonId.ThievesTown,
        DungeonId.IcePalace, DungeonId.MiseryMire, DungeonId.TurtleRock,
        DungeonId.GanonsTower,
    };

    // Each dungeon's home screen on the overworld grid (AreaId names in the
    // API docs): buying its map clears fog in a radius around here.
    private static readonly Dictionary<DungeonId, AreaId> DungeonHome = new()
    {
        [DungeonId.HyruleCastle] = AreaId.HyruleCastle,
        [DungeonId.EasternPalace] = AreaId.EasternPalace,
        [DungeonId.DesertPalace] = AreaId.Desert,
        [DungeonId.TowerOfHera] = AreaId.DeathMountainWest,
        [DungeonId.AgahnimsTower] = AreaId.HyruleCastle,
        [DungeonId.PalaceOfDarkness] = AreaId.PalaceOfDarkness,
        [DungeonId.SwampPalace] = AreaId.SwampPalace,
        [DungeonId.SkullWoods] = AreaId.SkullWoods,
        [DungeonId.ThievesTown] = AreaId.VillageOfOutcasts,
        [DungeonId.IcePalace] = AreaId.IcePalace,
        [DungeonId.MiseryMire] = AreaId.MiseryMire,
        [DungeonId.TurtleRock] = AreaId.TurtleRock,
        [DungeonId.GanonsTower] = AreaId.DarkDeathMountainWest,
    };

    // Region names shown in Tingle's Wares (mock contract) and used for
    // the selected map's "Clears fog:" note.
    private static readonly Dictionary<DungeonId, string> DungeonRegion = new()
    {
        [DungeonId.HyruleCastle] = "Castle grounds",
        [DungeonId.EasternPalace] = "East Hyrule",
        [DungeonId.DesertPalace] = "Desert of Mystery",
        [DungeonId.TowerOfHera] = "Death Mountain",
        [DungeonId.AgahnimsTower] = "Castle grounds",
        [DungeonId.PalaceOfDarkness] = "Dark east",
        [DungeonId.SwampPalace] = "Dark south",
        [DungeonId.SkullWoods] = "Dark northwest",
        [DungeonId.ThievesTown] = "Village of Outcasts",
        [DungeonId.IcePalace] = "Dark lake",
        [DungeonId.MiseryMire] = "Dark southwest",
        [DungeonId.TurtleRock] = "Dark Death Mountain",
        [DungeonId.GanonsTower] = "Dark Death Mountain",
    };

    // Story-integral spots: guaranteed flyby on first eligible entry, once
    // per spot per file, on top of the random director. Dark World spots
    // additionally wait for Agahnim beaten (early mirror/portal visits do
    // not spend them).
    private sealed record StorySpot(string Key, AreaId[] Areas, bool Dark);
    private static readonly StorySpot[] StorySpots =
    {
        new("kakariko", new[] { AreaId.Kakariko }, false),
        new("eastern", new[] { AreaId.EasternPalace }, false),
        new("desert", new[] { AreaId.Desert }, false),
        new("hera", new[] { AreaId.DeathMountainFoot, AreaId.DeathMountainWest }, false),
        new("lake", new[] { AreaId.LakeHylia }, false),
        new("zora", new[] { AreaId.ZoraRiver, AreaId.ZoraWaterfall }, false),
        new("pyramid", new[] { AreaId.Pyramid }, true),
        new("darkness", new[] { AreaId.PalaceOfDarkness }, true),
        new("swamp", new[] { AreaId.SwampPalace }, true),
        new("skull", new[] { AreaId.SkullWoods }, true),
        new("thieves", new[] { AreaId.VillageOfOutcasts }, true),
        new("ice", new[] { AreaId.IcePalace }, true),
        new("mire", new[] { AreaId.MiseryMire }, true),
        new("turtle", new[] { AreaId.TurtleRock }, true),
        new("ganon", new[] { AreaId.DarkDeathMountainWest }, true),
    };

    public override void Load(ModContext context)
    {
        _ctx = context;
        _settings = new Settings(context);
        _type = context.RegisterSprite(new TingleType());
        _companionType = context.RegisterSprite(new CompanionType());
        _tunerItem = context.RegisterItem(new TunerItem(this));

        // Achievements (per game file; the engine honors the file's
        // achievements-off option — Unlock/Progress then do nothing).
        // Icon: front holding-map balloon frame from the sliced sheet.
        _spotted = context.Achievements.Add("spotted_tingle", "Spotted Tingle!",
            "Spot Tingle drifting by on his balloon.", icon: ArtData.Balloon, frame: 3);
        _watcher = context.Achievements.Add("tingle_watcher", "Tingle Watcher",
            "Spot Tingle on 10 different flybys.", goal: 10, hidden: true,
            icon: ArtData.Balloon, frame: 4);

#if !HK_CATALOGUE
        // Debug summon (gated by the Debug Spawn ticker, default Off).
        // Owner-only: not registered in the catalogue build at all.
        // G is unused by the game's defaults (F1-F10 are save-state slots,
        // so no function key); controller left unbound, rebindable in
        // Options -> Controls -> Change buttons under this mod's name.
        var spawnControl = context.AddControl("spawnTingle", "Spawn Tingle",
            "Debug: summon a Tingle flyby now (only works while Debug Spawn is On in this mod's settings).",
            ControlInput.OfKey(Keys.G), null);
        spawnControl.Pressed.Subscribe(OnDebugSpawnPressed);
#endif

        TingleType.LogSink = Log;
        // Route A (fallback + grounded flinch): every hit on Tingle is
        // cancelled — he is never damaged. Arrow/silver-arrow airborne pops
        // the balloon if the ancilla poll somehow missed; sword/bomb grounded
        // flinches. Enemy projectiles never reach this (not Link's weapons).
        Game.Events.Sprites.Damaging.Subscribe(e =>
        {
            // P2 Tingle is never popped or flinched by P1 (or anything).
            if (_companionSprite != null && e.Sprite == _companionSprite)
            {
                e.Cancel = true;
                return;
            }
            if (_tingle == null || e.Sprite != _tingle) return;
            e.Cancel = true;
            var f = _type.Flight;
            if (f == null) return;
            if (e.Weapon is Weapon.Arrow or Weapon.SilverArrow)
                _type.PopBalloon(_tingle, "Damaging event");
            else if (e.BySword || e.Weapon == Weapon.Bomb)
                _type.Flinch(f);
        });

        Game.Events.World.AreaEntered.Subscribe(_ =>
        {
            _roamFrames = 0;
            _rollPending = true;
        });
        Game.Events.Frame.Ended.Subscribe(_ => OnFrame());
        Game.Events.Input.Read.Subscribe(OnInput);
        Game.Events.Text.Closed.Subscribe(_ =>
        {
            if (_textsAwaiting <= 0 || --_textsAwaiting > 0) return;
            var after = _afterTexts; _afterTexts = null;
            after?.Invoke();
        });
        // Fog of war over the world map (X outdoors and the flute map,
        // both IsShown) and on the panel map when there is one.
        Game.Ui.Hud.AddFixed(DrawFog);
        Game.Ui.Hud.AddFixed(DrawHudNote);
        Game.World.Map.DrawOnPanel(DrawFogPanel);

        context.AddMenu("Settings", () => new ModMenu("Tingle the Map Seller",
                "Shoot Tingle down with an arrow and talk to him: he sells any dungeon map you do not have for 100 rupees.")
            .Choice("Encounters", new[] { "Rare", "Normal", "Often" },
                () => _settings.Encounters, v => _settings.Encounters = v,
                "How often Tingle drifts across the screen once you have the bow. Normal: about one screen in six, guaranteed within nine.")
#if !HK_CATALOGUE
            .Choice("Debug Spawn", new[] { "Off", "On" },
                () => _settings.DebugSpawn ? 1 : 0, v => _settings.DebugSpawn = v == 1,
                "For testing: when On, pressing the Spawn Tingle control (G by default, rebind in Options -> Controls) summons a flyby immediately, ignoring encounter chance, cooldown and the bow. Debug flybys do not count toward achievements or the first-appearance guarantee.")
#endif
            .Choice("Map Fog", new[] { "Off", "On" },
                () => _settings.MapFog ? 1 : 0, v => _settings.MapFog = v == 1,
                "The X-button world map is covered in fog where Link has not been; visiting a screen clears it, and buying a dungeon map from Tingle clears the fog around that dungeon.")
            .Choice("Story Spots", new[] { "Off", "On" },
                () => _settings.StorySpots ? 1 : 0, v => _settings.StorySpots = v == 1,
                "Tingle is guaranteed to drift by the first time you reach each story place (Kakariko, the Eastern Palace, the Pyramid, and so on) with the bow, on top of his random flybys.")
            .Choice("Store Theme", new[] { "Parchment", "Dark" },
                () => _settings.StoreTheme, v => _settings.StoreTheme = v,
                "How Tingle's Wares, his map store screen, looks. You can also switch it inside the store with the X button (Page Down), Tab, or by clicking the theme pill; that updates this setting too.")
            .Choice("2P Tingle", new[] { "Off", "On" },
                () => _settings.TwoPlayer ? 1 : 0, v => _settings.TwoPlayer = v == 1,
                "Master switch for 2P Tingle. Buy the Tingle Tuner from Tingle (200 rupees) to unlock it: using the Tuner calls player 2 in or sends him away, as do Num- and N. A second player flies Tingle on the same keyboard (player 1 keeps the controller or the usual keys; two controllers on one PC cannot be told apart by the game). Numpad: 8/4/5/6 fly, Num0 drops a bomb, Num+ opens Tingle's Wares, Num. dances. IJKL: I/J/K/L fly, O drops a bomb, Y opens the store, H dances. While 2P Tingle is joined, the wandering NPC Tingle stays away; player 1's arrows cannot pop player 2.")
            .Choice("Bomb Cost", new[] { "Free", "5 rupees", "10 rupees", "20 rupees" },
                () => _settings.BombCostIndex, v => _settings.BombCostIndex = v,
                "What each 2P bomb drop costs, taken from Link's wallet (Tingle Tuner style). The bombs are the game's real bombs: they crack walls, hurt enemies, and hurt Link too. 2.5 second cooldown, at most two Tingle bombs out at once.")
            .Choice("2P Keys", new[] { "Both", "Numpad", "IJKL" },
                () => _settings.TwoPlayerKeys, v => _settings.TwoPlayerKeys = v,
                "Which keyboard scheme player 2 uses. Both (default) keeps the numpad and IJKL schemes live at the same time; neither clashes with the game's default keys or this mod's other controls."));

        Log("Hyper Kasual Tingle 0.5.0 (talk + Tingle's Wares + fog + story spawns + Tingle Tuner item + local 2P) loaded");
    }

    private bool Eligible(bool allowPyramid = false)
    {
        var world = Game.World;
        if (!world.IsPlaying || world.IsIndoors || world.CurrentDungeon != null)
            return false;
        if (!Game.Items[ItemId.Bow].Has) return false;          // no bow, no Tingle
        if (Game.Link.IsBunny) return false;
        if (Game.Story.Progress < StoryProgress.ZeldaRescued) return false;  // rain opening
        var area = world.Area;
        if (area == null) return false;
        int a = (int)area.Value;
        if (a >= 128) return false;                              // special areas incl. Master Sword grove (128)
        if (!allowPyramid && area.Value is AreaId.Pyramid or AreaId.PyramidNE or AreaId.PyramidSW or AreaId.PyramidSE)
            return false;   // random flybys stay off the Pyramid; its story spot may
        return true;
    }

    private bool AllMapsOwned()
    {
        for (int i = 1; i <= 13; i++)
            if (!Game.World.Dungeons[(DungeonId)i].HasMap) return false;
        return true;
    }

    private void OnFrame()
    {
        var world = Game.World;
        bool playing = world.IsPlaying;
        _playingFrames = playing ? _playingFrames + 1 : 0;
        UpdateCompanion(playing);
        if (_hudNoteLeft > 0) _hudNoteLeft--;

        // A live flyby: watch for its end / world moving on.
        if (_tingle != null)
        {
            if (!_tingle.Exists)
            {
                // Gone with the world (death, save/quit, reload): director
                // resets, cooldowns cleared, pity kept (PLAN.md section 3).
                _tingle = null; _type.Flight = null;
                _cooldownFrames = 0;
                return;
            }
            var f = _type.Flight;
            // Spotted: balloon center actually inside the view while playing
            // (not merely spawned off-screen). Once per flyby.
            if (f != null && !f.Spotted && playing && f.State == TingleState.Flyby)
            {
                var view = world.View;
                double cx = f.X + 8, cy = f.Y + 16 - _tingle.Z - 20;
                if (cx >= view.X && cx < view.X + view.Width
                    && cy >= view.Y && cy < view.Y + view.Height)
                {
                    f.Spotted = true;
                    if (f.Debug)
                    {
                        Log("Debug Tingle flyby spotted (no achievement credit)");
                        return;
                    }
                    _ctx.FileData.Set("flybysSeen", _ctx.FileData.Get("flybysSeen", 0) + 1);
                    _spotted?.Unlock();
                    if (_watcher != null && !_watcher.IsUnlocked)
                        _watcher.Progress = Math.Min(_watcher.Goal, _watcher.Progress + 1);
                    Log("Tingle spotted (achievement check)");
                }
            }
            if (f != null && f.Done)
            {
                bool wasDebug = f.Debug;
                var outcome = f.Bought ? TingleOutcome.Purchased
                    : f.Broke ? TingleOutcome.Broke : f.Outcome;
                RememberRegion(f);
                _tingle.Remove();
                _tingle = null; _type.Flight = null;
                // Ignored 90 s; shot down 180 s; broke 120 s; purchase 300 s.
                if (!wasDebug) SetCooldown(outcome switch
                {
                    TingleOutcome.Purchased => 300,
                    TingleOutcome.Broke => 120,
                    TingleOutcome.ShotDown => 180,
                    _ => 90,
                });
                return;
            }
            // Link went indoors or left the spawn area behind: despawn quietly,
            // half cooldown — he didn't snub Tingle, the world moved.
            if (world.IsIndoors || (world.Area != null && f != null && world.Area.Value != f.SpawnArea
                                    && !world.IsOnScreen(_tingle.X - 64, _tingle.Y - 64, 160, 160)))
            {
                bool wasDebug = f?.Debug == true;
                bool grounded = f != null && f.State != TingleState.Flyby; // shot down already
                _tingle.Remove();
                _tingle = null; _type.Flight = null;
                // Left him grounded: shot-down cooldown. Airborne: half.
                if (!wasDebug) SetCooldown(grounded ? 180 : 45);
                return;
            }
            // Sustained non-play (cutscene): airborne he flees; grounded he
            // waits (text boxes pause the world anyway). Brief menus: waits.
            _notPlayingFrames = playing ? 0 : _notPlayingFrames + 1;
            if (_notPlayingFrames > Fps && !world.IsIndoors
                && (f == null || f.State is TingleState.Flyby or TingleState.Departure))
            {
                bool wasDebug = f?.Debug == true;
                bool shotDown = f != null && f.State == TingleState.Departure;
                _tingle.Remove();
                _tingle = null; _type.Flight = null;
                _notPlayingFrames = 0;
                if (!wasDebug) SetCooldown(shotDown ? 180 : 45);
            }
            return;                                    // never two at once
        }

        if (!playing || world.IsIndoors) return;       // timers run in outdoor play only
        // 2P Tingle is here: no NPC encounters, story spots not spent,
        // no achievements. Fog marking is the engine's and keeps working.
        if (_companion != null) return;

        // Story spot: guaranteed first-visit flyby. Bypasses roll, pity and
        // cooldown; respects an active instance (handled above) and the
        // normal eligibility rules; normal cooldown applies afterwards.
        if (_settings.StorySpots && _playingFrames >= 30 && world.Area is { } here)
        {
            var spot = StorySpots.FirstOrDefault(sp => sp.Areas.Contains(here)
                && !_ctx.FileData.Get("storySpot_" + sp.Key, false)
                && (!sp.Dark || Game.Story.Progress >= StoryProgress.AgahnimBeaten));
            if (spot != null && Eligible(allowPyramid: spot.Key == "pyramid"))
            {
                _ctx.FileData.Set("storySpot_" + spot.Key, true);
                _rollPending = false;
                Log($"Tingle story spot: {spot.Key} (area {here})");
                SpawnFlyby();
                return;
            }
        }

        if (_cooldownFrames > 0) { _cooldownFrames--; return; }

        // First-encounter guarantee: first eligible Light World entry with bow.
        if (!_firstPending && !_ctx.FileData.Get("firstFlybyDone", false)
            && !world.IsDarkWorld && Game.Items[ItemId.Bow].Has)
            _firstPending = true;

        // Roam roll: every 45 s outdoors in the same area.
        _roamFrames++;
        if (_roamFrames >= 45 * Fps) { _roamFrames = 0; _rollPending = true; }

        if (!_rollPending && !_firstPending) return;
        if (_playingFrames < 30) return;               // never spawn mid-scroll/transition
        if (!Eligible()) { _rollPending = false; return; }   // firstPending waits for a good screen

        bool guaranteed = _firstPending || _failedRolls >= PityLimit();
        _rollPending = false;
        if (guaranteed || _rng.Next(RollSides()) == 0)
        {
            _failedRolls = 0;
            if (_firstPending)
            {
                _firstPending = false;
                _ctx.FileData.Set("firstFlybyDone", true);
            }
            SpawnFlyby();
        }
        else
        {
            _failedRolls++;
        }
    }

    private int RollSides() => AllMapsOwned() ? _settings.RollSides * 2 : _settings.RollSides;
    private int PityLimit() => AllMapsOwned() ? 14 : _settings.PityAt;

    private void SetCooldown(int seconds) =>
        _cooldownFrames = (int)(seconds * Fps * _settings.CooldownScale);

    private void OnDebugSpawnPressed()
    {
        if (!_settings.DebugSpawn) return;             // ticker Off: button does nothing
        if (_companion != null)
        {
            Log("Debug spawn blocked: 2P Tingle is joined (NPC Tingle stays away)");
            return;
        }
        var world = Game.World;
        if (_tingle != null)
        {
            Log("Debug spawn blocked: a Tingle flyby is already active");
            return;
        }
        if (!world.IsPlaying)
        {
            Log("Debug spawn blocked: not in play (menu/text/transition)");
            return;
        }
        if (world.IsIndoors || world.CurrentDungeon != null)
        {
            Log("Debug spawn blocked: indoors/dungeon (flybys are overworld only)");
            return;
        }
        // Bypasses roll/pity/cooldown/bow/story eligibility on purpose;
        // does not touch _failedRolls, firstFlybyDone, or achievements.
        Log("Debug spawn: summoning Tingle flyby on command");
        SpawnFlyby(debug: true);
    }

    private void SpawnFlyby(bool debug = false)
    {
        var view = Game.World.View;                    // (X, Y, Width, Height) world px
        int dir = _rng.Next(2) == 0 ? 1 : -1;
        double startX = dir > 0 ? view.X - 48 : view.X + view.Width + 32;
        double endX = dir > 0 ? view.X + view.Width + 48 : view.X - 64;
        double baseY = view.Y + view.Height * (0.25 + _rng.NextDouble() * 0.35);
        // Crossing scaled by view width: ~7 s of drift (hover adds 2.5 s).
        double speed = Math.Abs(endX - startX) / (7.0 * Fps) * dir;

        _type.Flight = new Flight
        {
            X = startX,
            Y = baseY,
            BaseY = baseY,
            Speed = speed,
            Dir = dir,
            EndX = endX,
            CenterX = view.X + view.Width / 2.0 - 8,
            SpawnArea = Game.World.Area ?? AreaId.LinksHouse,
            Debug = debug,
        };
        _tingle = _type.Spawn((int)startX, (int)baseY);
        if (_tingle == null)
        {
            _type.Flight = null;
            if (!debug) SetCooldown(30);               // no free slot: try again soon
            Log("Tingle flyby: no sprite slot, retrying after short cooldown");
        }
        else
        {
            Log($"Tingle flyby spawned dir={dir} area={_type.Flight.SpawnArea} debug={debug}");
        }
    }

    // ---- Phase 3: talk + shop (PLAN.md sections 5-6) ----

    private void OnInput(InputArgs e)
    {
        if ((e.Pressed & Triforge.Api.Buttons.A) == 0) return;
        var f = _type?.Flight;
        if (_tingle == null || f == null || f.Talking) return;
        if (f.State != TingleState.GroundIdle || !Game.World.IsPlaying) return;
        double dx = Game.Link.X - f.X, dy = Game.Link.Y - f.Y;
        if (dx * dx + dy * dy > 30 * 30) return;
        bool facing = Math.Abs(dx) >= Math.Abs(dy)
            ? Game.Link.Facing == (dx >= 0 ? Facing.Left : Facing.Right)
            : Game.Link.Facing == (dy >= 0 ? Facing.Up : Facing.Down);
        if (!facing) return;
        e.Held &= ~Triforge.Api.Buttons.A;                  // the press talks, not dashes/lifts
        StartTalk(f);
    }

    /// <summary>Tingle's voice: splices of a clip Travis supplied (private
    /// playtest only — catalogue release must remove/replace, other-game
    /// audio). False (missing file/format) just stays silent.</summary>
    private void Voice(string file, float volume = 0.9f) =>
        Game.Sound.PlayEffectFile(_ctx, $"Content/{file}.ogg", 0f, volume);

    private void ShowLines(Action after, params string[] lines)
    {
        _textsAwaiting = lines.Length;
        _afterTexts = after;
        foreach (var line in lines) Game.Texts.Show(line);
    }

    private List<Dungeon> MissingMaps() =>
        StoryOrder.Select(id => Game.World.Dungeons[id]).Where(d => !d.HasMap).ToList();

    private void RememberRegion(Flight f)
    {
        // "LinksHouse" -> "Links House" style prettifying of the area name.
        string name = f.SpawnArea.ToString();
        var pretty = string.Concat(name.Select((c, i) =>
            i > 0 && char.IsUpper(c) && !char.IsUpper(name[i - 1]) ? " " + c : c.ToString()));
        _ctx.FileData.Set("lastRegion", pretty);
    }

    private void StartTalk(Flight f)
    {
        f.Talking = true;
        f.Talks++;
        f.GroundLeft = 60 * Fps;               // timer resets on any talk
        RememberRegion(f);
        Log($"Tingle talk #{f.Talks} (met={_ctx.FileData.Get("met", false)}, " +
            $"missing={MissingMaps().Count}, rupees={Game.Link.Rupees}, debug={f.Debug})");

        if (MissingMaps().Count == 0)
        {
            _type.Dance(f, chime: false);
            Voice(_ctx.FileData.Get("met", false) ? "tingle-blip" : "tingle-chant-full");
            _ctx.FileData.Set("met", true);
            if (!TunerOwned)
                ShowLines(() => OpenStore(f, StorePitch()),
                "[Name]! You have every dungeon map! Tingle is so proud!",
                $"But wait - the Tingle Tuner! Only {TunerPrice} rupees, and Tingle comes when you call!");
            else
                ShowLines(() => OpenStore(f,
                    "You have every dungeon map! Tingle has nothing left to sell... Tingle is so proud, and so poor."),
                "[Name]! You have every dungeon map! Tingle has nothing left to sell... Tingle is so proud, and so poor.",
                "Fly with Tingle sometime. Kooloo-Limpah!");
            return;
        }

        if (!_ctx.FileData.Get("met", false))
        {
            _ctx.FileData.Set("met", true);
            _type.Dance(f, chime: false);
            Voice("tingle-chant-full");
            ShowLines(() => OpenStore(f, StorePitch()),
                "Ooh! You shot Tingle down! ...Tingle is not angry. Tingle is impressed!",
                "Tingle flies all over Hyrule drawing maps. Dungeon maps! The truest treasure!",
                $"For {MapPrice} rupees, Tingle will sell you a map you do not have. Kooloo-Limpah!");
            return;
        }

        string greeting;
        if (f.Talks >= 3 && !f.Bought)
        {
            greeting = "Tingle is still here, [Name]. The maps are also still here.";
        }
        else if (Game.World.IsDarkWorld)
        {
            greeting = $"This dark sky makes Tingle's maps spooky. Same price, [Name]! Tingle is fair!";
        }
        else
        {
            string[] greetings =
            {
                "Ah, [Name]! Tingle's balloon missed you. Tingle also missed you.",
                "You have the look of a hero who is lost. Tingle can fix that!",
                "Kooloo-Limpah! The wind brought Tingle, and Tingle brought maps!",
                "Shh. Tingle was napping up there. ...Tingle forgives you.",
                "Tingle's good looks? Drawn by the great CuccoDominatePigs! Kooloo-Limpah!",
            };
            string lastRegion = _ctx.FileData.Get("lastRegion", "");
            if (!string.IsNullOrEmpty(lastRegion) && _rng.Next(3) == 0)
            {
                greeting = $"Tingle last saw you near {lastRegion}. The wind remembers!";
            }
            else
            {
                int pick;
                do { pick = _rng.Next(greetings.Length); } while (pick == _lastGreeting);
                _lastGreeting = pick;
                greeting = greetings[pick];
            }
        }
        Voice("tingle-blip");
        ShowLines(() => OpenStore(f, StorePitch()), greeting);
    }

    private string StorePitch() => !TunerOwned
        ? $"And look! The Tingle Tuner, only {TunerPrice} rupees! Call Tingle anytime - a friend can fly him and drop bombs!"
        : Game.Link.Rupees < MapPrice
        ? $"Ooh... Tingle's maps are {MapPrice} rupees. Even Tingle must eat. Come back richer!"
        : "Which map will it be? Every map clears the fog around its dungeon, too!";

    /// <summary>Tingle's Wares (v0.3.0): the custom store screen replaces
    /// the engine paging shop. All 13 maps listed, owned greyed; buying
    /// happens in place and the store stays open for more.</summary>
    private void OpenStore(Flight f, string speech)
    {
        var entries = StoryOrder
            .Select(id => new TingleWaresScreen.Entry(
                Game.World.Dungeons[id], DungeonRegion[id]))
            .ToList();
        Log($"Tingle's Wares opened (theme={(_settings.StoreTheme == 0 ? "Parchment" : "Dark")}, " +
            $"missing={MissingMaps().Count}, rupees={Game.Link.Rupees}, debug={f.Debug})");
        Game.Ui.Screens.Open(new TingleWaresScreen(entries, MapPrice, speech,
            () => _settings.StoreTheme, v => _settings.StoreTheme = v,
            dungeon => BuyMap(f, dungeon),
            result => OnStoreLeave(f, result),
            () => TunerOwned, TunerPrice, () => BuyTuner(f)));
    }

    /// <summary>One purchase from the store screen: deduct, grant, reveal.
    /// The screen stays open; dance/fanfare wait until he leaves (the game
    /// is paused under the screen), the chant plays in-store.</summary>
    private bool BuyMap(Flight f, Dungeon dungeon)
    {
        if (!BuyMapCore(dungeon, f.Debug)) return false;
        f.Bought = true;
        return true;
    }

    private bool BuyMapCore(Dungeon dungeon, bool debug)
    {
        if (dungeon.HasMap || Game.Link.Rupees < MapPrice) return false;
        Game.Link.Rupees -= MapPrice;
        dungeon.HasMap = true;
        RevealAround(dungeon.Id);
        int purchases = _ctx.FileData.Get("purchases", 0) + 1;
        _ctx.FileData.Set("purchases", purchases);
        Log($"Tingle sold the {dungeon.Name} map in Tingle's Wares " +
            $"(purchase #{purchases}, rupees left={Game.Link.Rupees}, debug={debug})");
        Voice("tingle-chant-full");
        return true;
    }

    // ---- v0.5.0: Tingle Tuner item (unlocks 2P) ----
    private bool TunerOwned => _ctx.FileData.Get("tunerOwned", false);

    private bool BuyTuner(Flight f)
    {
        if (!BuyTunerCore(f.Debug)) return false;
        f.Bought = true;
        return true;
    }

    private bool BuyTunerCore(bool debug)
    {
        if (TunerOwned || Game.Link.Rupees < TunerPrice) return false;
        Game.Link.Rupees -= TunerPrice;
        _ctx.FileData.Set("tunerOwned", true);
        EnsureTunerItem();
        Log($"Tingle sold the Tingle Tuner (rupees left={Game.Link.Rupees}, debug={debug})");
        Voice("tingle-chant-full");
        return true;
    }

    // Item presence follows the per-file owned flag (item menu sync on
    // load; Give auto-equips to Y when empty, which is what we want).
    private void EnsureTunerItem()
    {
        var mods = Game.Items.Mods;
        if (TunerOwned && !mods.Has(_tunerItem)) mods.Give(_tunerItem);
        else if (!TunerOwned && mods.Has(_tunerItem)) mods.Take(_tunerItem);
    }

    /// <summary>Using the Tuner (Y) toggles 2P join/leave, same as Num-/N.
    /// Blocked gracefully in menus/text (not IsPlaying) and as bunny.</summary>
    private void UseTuner()
    {
        if (!Game.World.IsPlaying) return;
        if (Game.Link.IsBunny)
        {
            Note("Tingle cannot hear the Tuner like this!", 240);
            return;
        }
        if (!_settings.TwoPlayer)
        {
            Note("2P Tingle is Off in Settings", 240);
            return;
        }
        if (!TunerOwned)
        {
            Note("Buy the Tingle Tuner from Tingle first!", 300);
            return;
        }
        if (_p2Joined && _companion?.State != CompanionState.Leaving)
            StartCompanionLeave();
        else if (!_p2Joined)
            JoinCompanion();
    }

    private sealed class TunerItem : ModItemType
    {
        private readonly HyperKasualTingleMod _owner;
        public TunerItem(HyperKasualTingleMod owner) => _owner = owner;
        public override string Id => "TingleTuner";
        public override string Name => "Tingle Tuner";
        public override ModImage Icon => TunerArt.Icon;
        public override int MagicCost => 0;
        public override int Cooldown => 30;
        public override void Use(ItemUse use) => _owner.UseTuner();
    }

    private void OnStoreLeave(Flight f, TingleWaresScreen.Result result)
    {
        Log($"Tingle's Wares closed (bought={result.BoughtAny}, broke={result.BrokeAttempt}, " +
            $"allOwnedAtOpen={result.AllOwnedAtOpen})");
        if (result.BoughtAny)
        {
            // Fanfare + dance + farewell, then departure (purchase cooldown).
            _type.Dance(f, chime: false);
            Game.Link.ReceivePicture(result.BoughtTuner
                ? TunerArt.Icon
                : TingleWaresScreen.GameMapIcon() ?? ScrollIcon);
            ShowLines(() => Depart(f), MissingMaps().Count == 0
                ? "[Name]! You have every dungeon map! Tingle is so proud, and so poor. Fly with Tingle sometime!"
                : "Tingle will be in the sky, thinking of you. Kooloo-Limpah!");
        }
        else if (result.AllOwnedAtOpen)
        {
            f.Talking = false;
            f.GroundLeft = Math.Min(f.GroundLeft, 20 * Fps);  // proud, poor, leaving soon
        }
        else if (result.BrokeAttempt)
        {
            f.Broke = true;                    // broke cooldown when he leaves
            f.Talking = false;
            Log("Tingle: Link could not afford a map");
        }
        else
        {
            ShowLines(() => f.Talking = false,
                "No map today? Tingle will be in the sky, thinking of you.");
        }
    }

    private void Depart(Flight f)
    {
        f.Talking = false;
        Voice("kooloo-limpah");
        if (_tingle != null && f.State == TingleState.GroundIdle)
            _type.StartDeparture(_tingle, f);
    }

    // ---- v0.4.0: local 2P Tingle ----
    // P2 flies Tingle on the same keyboard. Both schemes live by default;
    // neither clashes with P1 defaults (arrows, A/Z/X/S/C/V, Enter, Right
    // Shift, Esc, M, P, F-keys), QoL's T/U, or this mod's G / store Tab.
    //   Numpad: 8/4/5/6 fly, Num0 bomb, Num+ store, Num. dance, Num- join/leave
    //   IJKL:   I/J/K/L fly, O bomb, Y store, H dance, N join/leave
    // (NumEnter deliberately avoided: it reads as Enter = Start.)

    private bool NumpadLive => _settings.TwoPlayerKeys != 2;
    private bool IjklLive => _settings.TwoPlayerKeys != 1;

    private void UpdateCompanion(bool playing)
    {
        // Raw held keys, whatever they do for P1 (HeldInputs).
        var held = new HashSet<Keys>();
        if (_settings.TwoPlayer)
            foreach (var input in Game.Controls.HeldInputs(true))
                if (input.Key is { } key) held.Add(key);
        bool Pressed(params Keys[] keys) => keys.Any(k => held.Contains(k) && !_prevKeys.Contains(k));
        bool Down(params Keys[] keys) => keys.Any(held.Contains);

        if (!_settings.TwoPlayer)
        {
            if (_companion != null) RemoveCompanion("2P Tingle setting turned Off");
            _p2Joined = false;
            _prevKeys = held;
            return;
        }

        if (playing) EnsureTunerItem();
        if (_tunerNoteCooldown > 0) _tunerNoteCooldown--;
        // 2P Tingle is controllable ONLY after buying the Tingle Tuner
        // from Tingle for 200 rupees (per-file flag). No debug bypass.
        // Enforcement: a P2 joined on another save file (or before this
        // rule) is removed until this file owns the Tuner.
        bool canJoin = TunerOwned;
        if (playing && !canJoin && (_p2Joined || _companion != null))
        {
            if (_companion != null) RemoveCompanion("Tingle Tuner not owned on this file");
            _p2Joined = false;
        }
        if (playing && !_joinHintShown && !_p2Joined && canJoin)
        {
            _joinHintShown = true;
            Note("Use the Tingle Tuner (or Num-/N) for 2P Tingle", 300);
        }

        // Join / leave toggle (only in play, so menus keep their keys).
        if (playing && ((NumpadLive && Pressed(Keys.Subtract)) || (IjklLive && Pressed(Keys.N))))
        {
            if (_p2Joined && _companion?.State != CompanionState.Leaving)
                StartCompanionLeave();
            else if (!_p2Joined && canJoin)
                JoinCompanion();
            else if (!_p2Joined && _tunerNoteCooldown <= 0)
            {
                _tunerNoteCooldown = 300;
                Game.Sound.PlayEffect(SoundEffect.Error);
                Note("Buy the Tingle Tuner from Tingle first!", 300);
                Log("2P join blocked: Tingle Tuner not owned");
            }
        }

        if (_companionSprite != null && !_companionSprite.Exists)
        {
            // World reset under him (death/reload): rejoin beside Link.
            _companionSprite = null; _companion = null; _companionType.C = null;
            if (_p2Joined && playing) SpawnCompanion();
        }
        else if (_p2Joined && _companion == null && playing)
        {
            SpawnCompanion();
        }

        var c = _companion;
        if (c == null) { _prevKeys = held; return; }
        c.Age++;
        c.StateAge++;
        if (c.DanceLeft > 0) c.DanceLeft--;
        if (c.CooldownLeft > 0) c.CooldownLeft--;
        c.Placed.RemoveAll(b => !b.Exists);
        c.BombReady = c.CooldownLeft <= 0 && Game.Link.Rupees >= _settings.BombCost
                      && c.Falling.Count + c.Placed.Count < 2;
        for (int i = c.Sparkles.Count - 1; i >= 0; i--)
        {
            var s = c.Sparkles[i];
            s.Age++; s.Y += 0.3;
            if (s.Age >= 30) c.Sparkles.RemoveAt(i); else c.Sparkles[i] = s;
        }

        double cruise = Game.World.IsIndoors ? 32 : 48;   // lower indoors
        switch (c.State)
        {
            case CompanionState.Joining:
            {
                double t = Math.Min(1, c.StateAge / 60.0);
                _companionSprite.Z = (int)Math.Round(cruise * (1 - (1 - t) * (1 - t)));
                if (c.StateAge >= 60)
                {
                    c.State = CompanionState.Active;
                    c.StateAge = 0;
                    Log("2P Tingle joined");
                }
                break;
            }
            case CompanionState.Leaving:
            {
                _companionSprite.Z = (int)Math.Round(cruise + c.StateAge * 0.8);
                c.X += 1.2 * c.FacingX;
                if (c.StateAge % 12 == 0) PuffCompanion(c);
                if (c.StateAge >= 90)
                {
                    RemoveCompanion("2P Tingle left");
                    _prevKeys = held;
                    return;
                }
                break;
            }
            case CompanionState.Active:
            {
                if (playing)
                {
                    double ix = 0, iy = 0;
                    if (NumpadLive)
                    {
                        if (Down(Keys.NumPad8)) iy -= 1;
                        if (Down(Keys.NumPad5)) iy += 1;
                        if (Down(Keys.NumPad4)) ix -= 1;
                        if (Down(Keys.NumPad6)) ix += 1;
                    }
                    if (IjklLive)
                    {
                        if (Down(Keys.I)) iy -= 1;
                        if (Down(Keys.K)) iy += 1;
                        if (Down(Keys.J)) ix -= 1;
                        if (Down(Keys.L)) ix += 1;
                    }
                    if (ix != 0 && iy != 0) { ix *= 0.7071; iy *= 0.7071; }
                    c.Moving = ix != 0 || iy != 0;
                    if (ix != 0) c.FacingX = ix > 0 ? 1 : -1;
                    double accel = c.DanceLeft > 0 ? 0.12 : 0.35;
                    c.Vx = (c.Vx + ix * accel) * 0.82;
                    c.Vy = (c.Vy + iy * accel) * 0.82;
                    double speed = Math.Sqrt(c.Vx * c.Vx + c.Vy * c.Vy);
                    if (speed > 2.6) { c.Vx *= 2.6 / speed; c.Vy *= 2.6 / speed; }
                    c.X += c.Vx;
                    c.Y += c.Vy;
                    if (c.Moving && c.Age % 24 == 0) PuffCompanion(c);

                    if ((NumpadLive && Pressed(Keys.NumPad0)) || (IjklLive && Pressed(Keys.O)))
                        DropBomb(c);
                    if ((NumpadLive && Pressed(Keys.Decimal)) || (IjklLive && Pressed(Keys.H)))
                    {
                        c.DanceLeft = 90;
                        Voice("tingle-blip");
                        Log("2P Tingle dance/taunt");
                    }
                    if ((NumpadLive && Pressed(Keys.Add)) || (IjklLive && Pressed(Keys.Y)))
                        OpenStore2P(c);
                }
                else c.Moving = false;

                // Tether: soft pull past 200 px from Link, hard clamp 260,
                // and stay inside the view so he never breaks streaming.
                double dx = Game.Link.X + 8 - (c.X + 8);
                double dy = Game.Link.Y + 8 - (c.Y + 8);
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist > 360)
                {
                    WarpCompanion(c, "left behind (transition/door)");
                }
                else
                {
                    if (dist > 200)
                    {
                        double pull = (dist - 200) / dist * 0.04;
                        c.X += dx * pull;
                        c.Y += dy * pull;
                    }
                    if (dist > 260)
                    {
                        c.X = Game.Link.X + 8 - dx / dist * 260 - 8;
                        c.Y = Game.Link.Y + 8 - dy / dist * 260 - 8;
                    }
                    var view = Game.World.View;
                    c.X = Math.Clamp(c.X, view.X - 4, view.X + view.Width - 20);
                    c.Y = Math.Clamp(c.Y, view.Y - 8, view.Y + view.Height - 24);
                }
                _companionSprite.Z = (int)Math.Round(cruise + Math.Sin(c.Age / 23.0) * 4);
                break;
            }
        }

        if (_companionSprite != null)
        {
            _companionSprite.X = (int)Math.Round(c.X);
            _companionSprite.Y = (int)Math.Round(c.Y);
            _companionSprite.Floor = Game.Link.Floor;
        }
        UpdateFallingBombs(c, playing);
        _prevKeys = held;
    }

    private void PuffCompanion(Companion c) =>
        c.Sparkles.Add((c.X + 2, c.Y - 34, 0));

    private void JoinCompanion()
    {
        // NPC Tingle yields the sky (no cooldown, no outcome): he's here.
        if (_tingle != null)
        {
            _tingle.Remove();
            _tingle = null; _type.Flight = null;
            Log("NPC Tingle despawned: 2P Tingle joining");
        }
        _p2Joined = true;
        SpawnCompanion();
    }

    private void SpawnCompanion()
    {
        _companion = new Companion
        {
            X = Game.Link.X + 28,
            Y = Game.Link.Y - 8,
            State = CompanionState.Joining,
        };
        _companionType.C = _companion;
        _companionSprite = _companionType.Spawn((int)_companion.X, (int)_companion.Y);
        if (_companionSprite == null)
        {
            _companion = null; _companionType.C = null;
            Note("2P Tingle could not join (no sprite slot)", 240);
            Log("2P Tingle join failed: no sprite slot");
            return;
        }
        Voice("tingle-blip");
        PuffCompanion(_companion);
        Note("2P Tingle joined! Num0/O drops a bomb", 300);
        Log($"2P Tingle spawning beside Link at ({(int)_companion.X},{(int)_companion.Y}) " +
            $"indoors={Game.World.IsIndoors} keys={_settings.TwoPlayerKeys} bombCost={_settings.BombCost}");
    }

    private void StartCompanionLeave()
    {
        _p2Joined = false;
        if (_companion == null) return;
        _companion.State = CompanionState.Leaving;
        _companion.StateAge = 0;
        Voice("kooloo-limpah");
        Note("2P Tingle left. Kooloo-Limpah!", 240);
        Log("2P Tingle leaving");
    }

    private void RemoveCompanion(string why)
    {
        _companionSprite?.Remove();
        _companionSprite = null;
        _companion = null;
        _companionType.C = null;
        Log($"2P Tingle removed: {why}");
    }

    private void WarpCompanion(Companion c, string why)
    {
        c.X = Game.Link.X + 28;
        c.Y = Game.Link.Y - 8;
        c.Vx = c.Vy = 0;
        PuffCompanion(c);
        Log($"2P Tingle warped beside Link: {why}");
    }

    private void DropBomb(Companion c)
    {
        int cost = _settings.BombCost;
        if (c.CooldownLeft > 0) return;                    // silent: reticle shows it
        if (c.Falling.Count + c.Placed.Count >= 2)
        {
            Game.Sound.PlayEffect(SoundEffect.Error);
            Note("Tingle: two bombs out already!", 180);
            return;
        }
        if (Game.Link.Rupees < cost)
        {
            Game.Sound.PlayEffect(SoundEffect.Error);
            Note($"Tingle needs {cost} rupees for a bomb!", 240);
            Log($"2P bomb refused: broke (rupees={Game.Link.Rupees}, cost={cost})");
            return;
        }
        Game.Link.Rupees -= cost;
        c.CooldownLeft = 150;                              // 2.5 s
        c.Falling.Add(new FallingBomb
        {
            X = c.X + 8,
            Y = c.Y + 15,
            Z = _companionSprite.Z,
            Vz = 0.5,
            Cost = cost,
        });
        Log($"2P Tingle dropped a bomb at ({(int)c.X + 8},{(int)c.Y + 15}) " +
            $"cost={cost} rupeesLeft={Game.Link.Rupees} indoors={Game.World.IsIndoors}");
    }

    private void UpdateFallingBombs(Companion c, bool playing)
    {
        if (!playing) return;   // fall pauses with the game (menus/text)
        for (int i = c.Falling.Count - 1; i >= 0; i--)
        {
            var b = c.Falling[i];
            if (b.Z > 0)
            {
                b.Vz += 0.35;                              // gravity, px/frame^2
                b.Z -= b.Vz;
                if (b.Z > 0) continue;
                b.Z = 0;
            }
            // Landed: swap in the game's own bomb at the target. PlaceBomb
            // sets one in front of Link (no bomb taken from his stock);
            // teleport it the same frame, before it is ever drawn there.
            // Null when Link is busy or the bomb limit is full: retry
            // briefly, then refund rather than eat the rupees.
            var bomb = Game.Effects.PlaceBomb();
            if (bomb == null)
            {
                if (++b.Retries < 30) continue;
                Game.Link.Rupees += b.Cost;
                c.Falling.RemoveAt(i);
                Note("Tingle's bomb fizzled (refunded)", 240);
                Log($"2P bomb swap failed after retries; refunded {b.Cost} rupees");
                continue;
            }
            bomb.X = (int)Math.Round(b.X);
            bomb.Y = (int)Math.Round(b.Y);
            bomb.Z = 0;
            bomb.VelocityX = 0;
            bomb.VelocityY = 0;
            bomb.VelocityZ = 0;
            bomb.Floor = Game.Link.Floor;
            c.Placed.Add(bomb);
            c.Falling.RemoveAt(i);
            Log($"2P bomb landed at ({bomb.X},{bomb.Y}); real bomb swapped in, fuse native");
        }
    }

    private void OpenStore2P(Companion c)
    {
        string speech = MissingMaps().Count == 0
            ? "You have every dungeon map! Tingle has nothing left to sell... Tingle is so proud, and so poor."
            : StorePitch();
        var entries = StoryOrder
            .Select(id => new TingleWaresScreen.Entry(
                Game.World.Dungeons[id], DungeonRegion[id]))
            .ToList();
        Log($"Tingle's Wares opened by 2P Tingle (missing={MissingMaps().Count}, rupees={Game.Link.Rupees})");
        Game.Ui.Screens.Open(new TingleWaresScreen(entries, MapPrice, speech,
            () => _settings.StoreTheme, v => _settings.StoreTheme = v,
            dungeon => BuyMapCore(dungeon, debug: false),
            result =>
            {
                Log($"Tingle's Wares closed (2P, bought={result.BoughtAny}, broke={result.BrokeAttempt})");
                if (result.BoughtAny)
                {
                    c.DanceLeft = 90;
                    Game.Link.ReceivePicture(result.BoughtTuner
                        ? TunerArt.Icon
                        : TingleWaresScreen.GameMapIcon() ?? ScrollIcon);
                }
            },
            () => TunerOwned, TunerPrice, () => BuyTunerCore(debug: false)));
    }

    private void Note(string text, int frames)
    {
        _hudNote = text;
        _hudNoteLeft = frames;
    }

    private void DrawHudNote(UiPainter p)
    {
        if (_hudNoteLeft <= 0 || _hudNote == null) return;
        float S = p.S;
        float w = p.Measure(_hudNote, UiTextSize.Normal).X + 36 * S;
        float x = (p.Width - w) / 2, y = p.Height - 64 * S;
        p.Round(new Rectangle((int)x, (int)y, (int)w, (int)(40 * S)),
            new Color(24, 32, 24) * 0.88f, 20 * S);
        p.RoundFrame(new Rectangle((int)x, (int)y, (int)w, (int)(40 * S)),
            new Color(201, 162, 39) * 0.9f, 20 * S);
        p.TextCentered(_hudNote, p.Width / 2f, y + 8 * S,
            new Color(245, 238, 214), UiTextSize.Normal);
    }

    // ---- v0.2.0: fog of war ----
    // Granularity: one overworld screen (512 world px, 8x8 per world),
    // read from the engine's own explored-places tracking
    // (Game.World.Map.IsExplored, kept with the game file, large areas
    // count for their four screens). No mod-side visited set to migrate:
    // existing files already have their visited screens, and the engine
    // recovers them from save flags for files older than the tracking.

    private void RevealAround(DungeonId id)
    {
        if (!DungeonHome.TryGetValue(id, out var home)) return;
        int homeId = (int)home, worldBase = homeId & 0x40;
        int hx = homeId & 7, hy = (homeId & 0x3f) >> 3;
        // Radius 2 screens (5x5) around the dungeon's home screen; Explore
        // also clears a large area's other screens where they overlap.
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
            {
                int x = hx + dx, y = hy + dy;
                if (x is < 0 or > 7 || y is < 0 or > 7) continue;
                Game.World.Map.Explore((AreaId)(worldBase | (y << 3) | x));
            }
        Log($"Tingle map purchase cleared fog around {home}");
    }

    private void DrawFog(UiPainter p)
    {
        if (!_settings.MapFog) return;
        var map = Game.World.Map;
        if (!map.IsShown || map.Presence <= 0) return;   // X map + flute map
        int baseId = map.IsDarkWorld ? 64 : 0;
        float a = map.Presence;
        var fog = new Color(22, 27, 43) * (0.88f * a);
        var cloud = new Color(96, 108, 138) * (0.16f * a);
        for (int row = 0; row < 8; row++)
            for (int col = 0; col < 8; col++)
            {
                if (map.IsExplored((AreaId)(baseId + row * 8 + col))) continue;
                if (map.PointOn(p, col * 512, row * 512) is not { } tl) continue;
                if (map.PointOn(p, (col + 1) * 512, (row + 1) * 512) is not { } br) continue;
                var rect = new Rectangle(
                    (int)MathF.Floor(MathF.Min(tl.X, br.X)), (int)MathF.Floor(MathF.Min(tl.Y, br.Y)),
                    (int)MathF.Ceiling(MathF.Abs(br.X - tl.X)) + 1,
                    (int)MathF.Ceiling(MathF.Abs(br.Y - tl.Y)) + 1);
                if (rect.Right < 0 || rect.Bottom < 0 || rect.Left > p.Width || rect.Top > p.Height)
                    continue;
                p.Fill(rect, fog);
                // Deterministic cloud puffs so cells read as fog, not tiles.
                if (rect.Width > 28)
                    for (int i = 0; i < 3; i++)
                    {
                        int h = (row * 8 + col) * 37 + i * 61;
                        var c = new Vector2(rect.X + rect.Width * (0.22f + (h % 53) / 100f),
                                            rect.Y + rect.Height * (0.25f + (h % 41) / 100f));
                        p.Disc(c, rect.Width * 0.30f, cloud);
                    }
            }
    }

    private void DrawFogPanel(UiPainter p, Func<float, float, Vector2> place)
    {
        if (!_settings.MapFog) return;
        var map = Game.World.Map;
        int baseId = map.IsDarkWorld ? 64 : 0;
        var fog = new Color(22, 27, 43) * 0.88f;
        for (int row = 0; row < 8; row++)
            for (int col = 0; col < 8; col++)
            {
                if (map.IsExplored((AreaId)(baseId + row * 8 + col))) continue;
                var tl = place(col * 512, row * 512);
                var br = place((col + 1) * 512, (row + 1) * 512);
                p.Fill(new Rectangle(
                    (int)MathF.Floor(MathF.Min(tl.X, br.X)), (int)MathF.Floor(MathF.Min(tl.Y, br.Y)),
                    (int)MathF.Ceiling(MathF.Abs(br.X - tl.X)) + 1,
                    (int)MathF.Ceiling(MathF.Abs(br.Y - tl.Y)) + 1), fog);
            }
    }

    // Code-drawn parchment scroll, 16x16: fallback purchase fanfare only if
    // the game's own dungeon-map icon (ReceiptIcon) is unavailable.
    private static ModImage _scroll;
    private static ModImage ScrollIcon
    {
        get
        {
            if (_scroll != null) return _scroll;
            var px = new uint[16 * 16];
            uint parchment = 0xFFF0DCA8, edge = 0xFFB08850, ink = 0xFF705838, roll = 0xFFD8B878;
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                {
                    if (x < 2 || x > 13 || y < 2 || y > 13) continue;
                    uint c = parchment;
                    if (x <= 3 || x >= 12) c = roll;                    // rolled ends
                    if (x == 2 || x == 13 || y == 2 || y == 13) c = edge;
                    if ((y == 5 || y == 8 || y == 11) && x >= 5 && x <= 10) c = ink;  // map lines
                    if (y == 8 && x == 8) c = 0xFFC03028;               // the X
                    px[y * 16 + x] = c;
                }
            return _scroll = new ModImage(16, 16, px);
        }
    }

}
