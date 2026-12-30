using System;
using Triforge.Api;

namespace HyperKasualTingle;

/// <summary>Settings: encounter frequency, debug spawn, map fog, story spots, store theme.</summary>
internal sealed class Settings
{
    private readonly ModContext _ctx;
    public Settings(ModContext ctx) => _ctx = ctx;

    // 0 rare, 1 normal, 2 often
    public int Encounters
    {
        get => Math.Clamp(_ctx.Settings.Get("encounters", 1), 0, 2);
        set => _ctx.Settings.Set("encounters", value);
    }

    // Debug summon ticker (default Off; button does nothing while Off).
    // Owner-only: compiled out of the catalogue build (HK_CATALOGUE), so
    // public players have no debug options at all; only Travis's private
    // build carries them.
    public bool DebugSpawn
    {
#if HK_CATALOGUE
        get => false;
        set { }
#else
        get => _ctx.Settings.Get("debugSpawn", 0) == 1;
        set => _ctx.Settings.Set("debugSpawn", value ? 1 : 0);
#endif
    }

    // Fog of war over the X-button world map (default On).
    public bool MapFog
    {
        get => _ctx.Settings.Get("mapFog", 1) == 1;
        set => _ctx.Settings.Set("mapFog", value ? 1 : 0);
    }

    // Guaranteed first-visit flybys at story spots (default On).
    public bool StorySpots
    {
        get => _ctx.Settings.Get("storySpots", 1) == 1;
        set => _ctx.Settings.Set("storySpots", value ? 1 : 0);
    }

    // Tingle's Wares store theme: 0 Parchment, 1 Dark (default Parchment).
    // Also switchable in-store (PageDown/X, Tab, theme pill), which writes here.
    public int StoreTheme
    {
        get => Math.Clamp(_ctx.Settings.Get("storeTheme", 0), 0, 1);
        set => _ctx.Settings.Set("storeTheme", Math.Clamp(value, 0, 1));
    }

    // 2P Tingle master switch (default On since v0.5.0: owning the
    // Tingle Tuner is the real gate, so solo play is unchanged until
    // Link buys it; an explicit Off from v0.4.0 is still honored).
    public bool TwoPlayer
    {
        get => _ctx.Settings.Get("twoPlayer", 1) == 1;
        set => _ctx.Settings.Set("twoPlayer", value ? 1 : 0);
    }

    // Rupees per 2P bomb drop, from Link's wallet: 0 Free, 1 = 5,
    // 2 = 10 (default, Tingle Tuner style), 3 = 20.
    public int BombCostIndex
    {
        get => Math.Clamp(_ctx.Settings.Get("bombCost", 2), 0, 3);
        set => _ctx.Settings.Set("bombCost", Math.Clamp(value, 0, 3));
    }
    public int BombCost => BombCostIndex switch { 0 => 0, 1 => 5, 3 => 20, _ => 10 };

    // 2P keys: 0 Both schemes live (default), 1 Numpad only, 2 IJKL only.
    public int TwoPlayerKeys
    {
        get => Math.Clamp(_ctx.Settings.Get("twoPlayerKeys", 0), 0, 2);
        set => _ctx.Settings.Set("twoPlayerKeys", Math.Clamp(value, 0, 2));
    }

    // Director numbers per frequency (PLAN.md sections 1 and 9).
    public int RollSides => Encounters switch { 0 => 10, 2 => 3, _ => 6 };
    public int PityAt => Encounters switch { 0 => 12, 2 => 5, _ => 8 };
    public double CooldownScale => Encounters switch { 0 => 1.5, 2 => 0.5, _ => 1.0 };
}
