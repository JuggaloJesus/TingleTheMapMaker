using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Triforge.Api;
using Triforge.Presentation.Ui;

namespace HyperKasualTingle;

/// <summary>
/// "Tingle's Wares": the custom store screen (v0.3.0), replacing the
/// engine's 2-offer paging shop. An HD screen (game pauses, music keeps
/// playing) drawn to the approved mocks (preview/store-ui-*.png, layout
/// contract tools/store_mock.py): header band with balloon medallion,
/// portrait card + speech bubble, wallet pill, all 13 dungeon maps in one
/// list (owned greyed with a check, cursor may land on them but they
/// cannot be bought twice), selected-map fog note, confirm modal, broke
/// state with red prices. Two themes — Parchment and Dark — chosen by the
/// Store Theme setting and switchable in-store (PageDown/X, Tab, or
/// clicking the theme pill); switching writes the setting back.
/// Title uses the engine's title font (Segoe UI family): the mock's serif
/// is not available to mods, so this is the honest compromise — layout,
/// colors and spacing follow the mock.
/// </summary>
internal sealed class TingleWaresScreen : ModHdScreen
{
    internal sealed record Entry(Dungeon Dungeon, string Region);
    internal sealed record Result(bool BoughtAny, bool BrokeAttempt, bool AllOwnedAtOpen, bool BoughtTuner);

    private readonly List<Entry> _entries;
    private readonly int _price;
    private readonly Func<int> _getTheme;
    private readonly Action<int> _setTheme;
    private readonly Func<Dungeon, bool> _buy;      // mod: deduct, HasMap, fog, voice
    private readonly Func<bool> _tunerOwned;
    private readonly int _tunerPrice;
    private readonly Func<bool> _buyTuner;          // mod: deduct, grant item, voice
    private readonly Action<Result> _onLeave;
    private readonly bool _allOwnedAtOpen;

    private int _sel;
    private int _scrollTop;                          // first visible row (touch/zoom)
    private bool _confirming;
    private bool _confirmYes = true;
    private string _speech;
    private string _speechBeforeConfirm;
    private bool _boughtAny;
    private bool _boughtTuner;
    private bool _brokeAttempt;
    private bool _left;
    private bool _tabWasDown;

    // Hit rectangles from the last Draw (mouse/touch), window pixels.
    private readonly Rectangle[] _rowRects;
    private Rectangle _themeRect, _buyRect, _notYetRect;
    private int _visibleRows = 13;

    public override bool MadeForTouch => true;
    public override bool KeepsSound => true;         // music plays under the store

    // Row 0 is the featured Tingle Tuner (one-time, unlocks 2P Tingle);
    // rows 1..13 are the dungeon maps.
    public TingleWaresScreen(List<Entry> entries, int price, string speech,
        Func<int> getTheme, Action<int> setTheme,
        Func<Dungeon, bool> buy, Action<Result> onLeave,
        Func<bool> tunerOwned, int tunerPrice, Func<bool> buyTuner)
    {
        _entries = entries;
        _price = price;
        _speech = speech;
        _getTheme = getTheme;
        _setTheme = setTheme;
        _buy = buy;
        _onLeave = onLeave;
        _tunerOwned = tunerOwned;
        _tunerPrice = tunerPrice;
        _buyTuner = buyTuner;
        _rowRects = new Rectangle[entries.Count + 1];
        _allOwnedAtOpen = entries.TrueForAll(e => e.Dungeon.HasMap);
        int firstMap = entries.FindIndex(e => !e.Dungeon.HasMap);
        _sel = !tunerOwned() ? 0 : firstMap >= 0 ? firstMap + 1 : 0;
    }

    private int RowCount => _entries.Count + 1;
    private bool TunerSel => _sel == 0;
    private Entry Sel => _entries[_sel - 1];
    private int SelPrice => TunerSel ? _tunerPrice : _price;
    private bool Affordable => Game.Link.Rupees >= SelPrice;

    private static void Sfx(SoundEffect e) => Game.Sound.PlayEffect(e);

    // ---------------- input ----------------

    public override void Update(UiInput input)
    {
        // In-store theme toggle: PageDown (X / Page Down), Tab, theme pill.
        bool tab = input.Keyboard.IsKeyDown(Keys.Tab);
        if (input.PageDown || (tab && !_tabWasDown)) ToggleTheme();
        _tabWasDown = tab;

        if (_confirming) { UpdateConfirm(input); return; }

        if (input.Back) { Leave(); return; }
        if (input.Up) Move(-1);
        if (input.Down) Move(1);
        if (input.Wheel != 0) Move(input.Wheel > 0 ? -1 : 1);
        if (input.Drag != 0) _scrollTop = ClampScroll(_scrollTop + (input.Drag > 0 ? -1 : 1));

        if (input.Click)
        {
            if (_themeRect.Contains(input.Mouse)) { ToggleTheme(); return; }
            for (int i = 0; i < RowCount; i++)
                if (_rowRects[i].Contains(input.Mouse))
                {
                    if (i == _sel) TryConfirm();
                    else { _sel = i; Sfx(SoundEffect.MenuCursor); }
                    return;
                }
        }
        if (input.Confirm) TryConfirm();
    }

    private void UpdateConfirm(UiInput input)
    {
        if (input.Left || input.Right)
        {
            _confirmYes = !_confirmYes;
            Sfx(SoundEffect.MenuCursor);
        }
        if (input.Click && _buyRect.Contains(input.Mouse)) { DoBuy(); return; }
        if (input.Click && _notYetRect.Contains(input.Mouse)) { CancelConfirm(); return; }
        if (input.Back) { CancelConfirm(); return; }
        if (input.Confirm)
        {
            if (_confirmYes) DoBuy(); else CancelConfirm();
        }
    }

    private void Move(int dir)
    {
        int next = Math.Clamp(_sel + dir, 0, RowCount - 1);
        if (next == _sel) return;
        _sel = next;
        Sfx(SoundEffect.MenuCursor);
    }

    private void ToggleTheme()
    {
        _setTheme(_getTheme() == 0 ? 1 : 0);
        Sfx(SoundEffect.MenuCursor);
    }

    private void TryConfirm()
    {
        if (TunerSel)
        {
            if (_tunerOwned())
            {
                Sfx(SoundEffect.Error);
                _speech = "The Tingle Tuner is already yours! Use it and Tingle comes flying!";
                return;
            }
            if (!Affordable)
            {
                _brokeAttempt = true;
                Sfx(SoundEffect.Error);
                _speech = $"Ooh... the Tingle Tuner is {_tunerPrice} rupees. Even Tingle must eat. Come back richer!";
                return;
            }
            _speechBeforeConfirm = _speech;
            _speech = "The Tingle Tuner! Tingle's finest invention! Call, and Tingle comes!";
            _confirming = true;
            _confirmYes = true;
            Sfx(SoundEffect.MenuOpen);
            return;
        }
        if (Sel.Dungeon.HasMap)
        {
            Sfx(SoundEffect.Error);
            _speech = $"That map is already yours! Tingle never sells twice.";
            return;
        }
        if (!Affordable)
        {
            _brokeAttempt = true;
            Sfx(SoundEffect.Error);
            _speech = $"Ooh... Tingle's maps are {_price} rupees. Even Tingle must eat. Come back richer!";
            return;
        }
        _speechBeforeConfirm = _speech;
        _speech = $"The {Sel.Dungeon.Name} map? A fine choice! Tingle approves!";
        _confirming = true;
        _confirmYes = true;
        Sfx(SoundEffect.MenuOpen);
    }

    private void CancelConfirm()
    {
        _confirming = false;
        _speech = _speechBeforeConfirm ?? _speech;
        Sfx(SoundEffect.MenuClose);
    }

    private void DoBuy()
    {
        _confirming = false;
        if (TunerSel)
        {
            if (!_buyTuner()) { Sfx(SoundEffect.Error); return; }
            _boughtAny = true;
            _boughtTuner = true;
            _speech = "The Tingle Tuner is yours! Equip it, use it, and Tingle comes flying! Kooloo-Limpah!";
            int nextMap = _entries.FindIndex(e => !e.Dungeon.HasMap);
            if (nextMap >= 0) _sel = nextMap + 1;
            return;
        }
        if (!_buy(Sel.Dungeon)) { Sfx(SoundEffect.Error); return; }
        _boughtAny = true;
        _speech = _entries.TrueForAll(e => e.Dungeon.HasMap)
            ? "Every dungeon map! Tingle is so proud, and so poor. Kooloo-Limpah!"
            : $"The {Sel.Dungeon.Name} map is yours, and the fog around it is cleared! Another, perhaps?";
        // Advance to the next unowned map for easy repeat buying.
        int next = _entries.FindIndex(_sel - 1, e => !e.Dungeon.HasMap);
        if (next < 0) next = _entries.FindIndex(e => !e.Dungeon.HasMap);
        if (next >= 0) _sel = next + 1;
    }

    private void Leave()
    {
        if (_left) return;
        _left = true;
        Sfx(SoundEffect.MenuClose);
        Close();
        _onLeave(new Result(_boughtAny, _brokeAttempt, _allOwnedAtOpen, _boughtTuner));
    }

    private int ClampScroll(int top) =>
        Math.Clamp(top, 0, Math.Max(0, RowCount - _visibleRows));

    // ---------------- themes (mock palette, tools/store_mock.py) ----------------

    private sealed record Theme(
        Color BgTop, Color BgBot, Color Panel, Color PanelEdge, Color InnerLine,
        Color Header, Color HeaderText, Color Sub, Color Ink, Color Dim, Color Faint,
        Color RowAlt, Color Sel, Color SelText, Color SelDim, Color Gold, Color Price,
        Color Owned, Color Card, Color Speech, Color Pill, Color PillText, Color Red);

    private static Color C(int r, int g, int b) => new(r, g, b);

    private static readonly Theme Parchment = new(
        C(38, 58, 40), C(16, 28, 20), C(243, 231, 196), C(120, 88, 38), C(176, 141, 74),
        C(34, 84, 48), C(246, 214, 120), C(214, 232, 200), C(62, 46, 24), C(130, 112, 80),
        C(168, 150, 112), C(236, 220, 178), C(34, 84, 48), C(250, 240, 205), C(190, 220, 180),
        C(198, 150, 52), C(146, 102, 20), C(120, 140, 105), C(250, 242, 214), C(255, 251, 236),
        C(34, 84, 48), C(250, 240, 205), C(172, 52, 40));

    private static readonly Theme Dark = new(
        C(24, 34, 30), C(8, 14, 12), C(30, 46, 38), C(198, 150, 52), C(110, 88, 40),
        C(18, 34, 26), C(246, 214, 120), C(170, 200, 175), C(238, 230, 205), C(168, 180, 160),
        C(110, 125, 110), C(36, 54, 44), C(198, 150, 52), C(40, 30, 10), C(90, 70, 25),
        C(220, 175, 80), C(240, 200, 110), C(130, 170, 135), C(38, 58, 47), C(44, 66, 53),
        C(198, 150, 52), C(40, 30, 10), C(240, 120, 100));

    // ---------------- drawing ----------------

    public override void Draw(UiPainter p)
    {
        var t = _getTheme() == 0 ? Parchment : Dark;
        float S = p.S;
        // Backdrop: vertical gradient + deterministic sparkles (mock).
        p.Veil(1, 2, new[] { t.BgTop, t.BgBot }, new Rectangle(0, 0, p.Width, p.Height));
        var rng = new Random(7);
        for (int i = 0; i < 90; i++)
        {
            float x = (float)rng.NextDouble() * p.Width, y = (float)rng.NextDouble() * p.Height;
            float r = (1f + (float)rng.NextDouble() * 1.6f) * S;
            float tw = 0.5f + 0.5f * MathF.Sin((float)p.Time * 1.7f + i);
            p.Disc(new Vector2(x, y), r, new Color(255, 240, 190) * (0.16f + 0.3f * tw));
        }

        float pw = Math.Min(1020 * S, p.Width - 24 * S);
        float ph = Math.Min(648 * S, p.Height - 24 * S);
        float px = (p.Width - pw) / 2, py = (p.Height - ph) / 2;
        p.Glow(new Vector2(p.Width / 2f, p.Height / 2f), pw * 0.58f, ph * 0.58f,
            new Color(255, 220, 130) * 0.20f);
        p.Round(R(px + 6 * S, py + 10 * S, pw, ph), Color.Black * 0.43f, 22 * S);
        p.Round(R(px, py, pw, ph), t.Panel, 22 * S);
        p.RoundFrame(R(px, py, pw, ph), t.PanelEdge, 22 * S);
        p.RoundFrame(R(px + 12 * S, py + 12 * S, pw - 24 * S, ph - 24 * S), t.InnerLine, 16 * S);
        Corner(p, px + 22 * S, py + 22 * S, 1, 1, t, S);
        Corner(p, px + pw - 22 * S, py + 22 * S, -1, 1, t, S);
        Corner(p, px + 22 * S, py + ph - 22 * S, 1, -1, t, S);
        Corner(p, px + pw - 22 * S, py + ph - 22 * S, -1, -1, t, S);

        // Header band.
        float hx = px + 28 * S, hy = py + 24 * S, hw = pw - 56 * S, hh = 84 * S;
        p.Round(R(hx, hy, hw, hh), t.Header, 14 * S);
        p.RoundFrame(R(hx, hy, hw, hh), t.Gold, 14 * S);
        float titleRoom = hw - 190 * S;
        float titleW = p.Measure("TINGLE'S WARES", UiTextSize.Title).X;
        float zoom = titleW > titleRoom ? titleRoom / titleW : 1f;
        p.Text("TINGLE'S WARES", hx + 30 * S, hy + 8 * S, t.HeaderText, UiTextSize.Title, zoom);
        p.Text(p.Ellipsis("Dungeon maps, drawn by Tingle himself  •  Kooloo-Limpah!", titleRoom, UiTextSize.Small),
            hx + 32 * S, hy + 56 * S, t.Sub, UiTextSize.Small);
        // Balloon medallion (fan-sheet frame as-is; catalogue: same permission blocker).
        float mx = hx + hw - 64 * S, my = hy + hh / 2;
        p.Disc(new Vector2(mx, my), 54 * S, t.Gold);
        p.Disc(new Vector2(mx, my), 51 * S, t.Card);
        DrawPixels(p, BalloonPixels, 32, 40, R(mx - 48 * S, my - 60 * S, 96 * S, 120 * S));

        float bodyY = hy + hh + 18 * S;
        float footerH = 58 * S;
        float bodyH = py + ph - footerH - bodyY;

        // Left column.
        float lx = px + 28 * S, lw = Math.Min(288 * S, pw * 0.30f);
        float cardH = Math.Min(178 * S, bodyH * 0.40f);
        p.Round(R(lx, bodyY, lw, cardH), t.Card, 14 * S);
        p.RoundFrame(R(lx, bodyY, lw, cardH), t.InnerLine, 14 * S);
        float bob = MathF.Sin((float)p.Time * 2.2f) * 3 * S;
        float port = Math.Min(132 * S, cardH - 54 * S);
        DrawPixels(p, StandingPixels, 24, 24,
            R(lx + (lw - port) / 2, bodyY + 6 * S + bob, port, port));
        p.TextCentered("Tingle, map seller", lx + lw / 2, bodyY + cardH - 46 * S, t.Ink, UiTextSize.Small);
        // In-mod credit for the fan sprite sheet (see CREDITS.txt).
        p.TextCentered(p.Ellipsis("Tingle Sprite Art By CuccoDominatePigs", lw - 16 * S, UiTextSize.Small),
            lx + lw / 2, bodyY + cardH - 25 * S, t.Dim, UiTextSize.Small);

        float sy = bodyY + cardH + 14 * S, speechH = 92 * S;
        p.Round(R(lx, sy, lw, speechH), t.Speech, 14 * S);
        p.RoundFrame(R(lx, sy, lw, speechH), t.InnerLine, 14 * S);
        p.Disc(new Vector2(lx + lw / 2, sy - 2 * S), 7 * S, t.Speech);
        p.Paragraph("“" + _speech + "”", lx + 20 * S, sy + 12 * S, lw - 40 * S,
            t.Ink, UiTextSize.Small, 4);

        float wy = sy + speechH + 12 * S;
        p.Round(R(lx, wy, lw, 52 * S), t.Pill, 26 * S);
        DrawPixels(p, RupeePixels, 12, 18, R(lx + 30 * S, wy + 12 * S, 24 * S, 28 * S));
        p.Text($"{Game.Link.Rupees} rupees", lx + 66 * S, wy + 13 * S, t.PillText, UiTextSize.Large);
        p.TextRight("wallet", lx + lw - 22 * S, wy + 16 * S, t.PillText, UiTextSize.Small);

        float dy = wy + 64 * S;
        if (dy + 80 * S < py + ph - footerH)
        {
            p.Text(TunerSel ? "Featured" : "Selected map", lx + 4 * S, dy, t.Dim, UiTextSize.Small);
            p.Text(p.Ellipsis(TunerSel ? "Tingle Tuner" : Sel.Dungeon.Name, lw, UiTextSize.Large),
                lx + 4 * S, dy + 20 * S, t.Ink, UiTextSize.Large);
            p.Paragraph(TunerSel
                    ? (_tunerOwned() ? "Already yours. Use it to call Tingle!" :
                        "Call Tingle to your side! A second player flies him and drops bombs.")
                    : Sel.Dungeon.HasMap ? "Already yours." : $"Clears fog: {Sel.Region}",
                lx + 4 * S, dy + 54 * S, lw - 8 * S, t.Dim, UiTextSize.Small, 3);
        }

        // Right list.
        float rx = lx + lw + 24 * S, rw = px + pw - 28 * S - rx;
        p.Text("DUNGEON MAPS", rx + 6 * S, bodyY - 2 * S, t.Dim, UiTextSize.Small);
        p.TextRight($"{_price} rupees each", rx + rw - 6 * S, bodyY - 2 * S, t.Dim, UiTextSize.Small);
        float ry = bodyY + 24 * S;
        float rowH = Math.Max(p.Touching ? 44 * S : 33 * S, p.LineHeight(UiTextSize.Normal) + 8 * S);
        _visibleRows = Math.Max(1, (int)((py + ph - footerH - ry) / rowH));
        if (_sel < _scrollTop) _scrollTop = _sel;
        if (_sel >= _scrollTop + _visibleRows) _scrollTop = _sel - _visibleRows + 1;
        _scrollTop = ClampScroll(_scrollTop);

        for (int i = 0; i < RowCount; i++) _rowRects[i] = Rectangle.Empty;
        for (int v = 0; v < _visibleRows && _scrollTop + v < RowCount; v++)
        {
            int i = _scrollTop + v;
            bool tunerRow = i == 0;
            var e = tunerRow ? null : _entries[i - 1];
            bool owned = tunerRow ? _tunerOwned() : e.Dungeon.HasMap, selected = i == _sel;
            int rowPrice = tunerRow ? _tunerPrice : _price;
            bool rowAffordable = Game.Link.Rupees >= rowPrice;
            float y = ry + v * rowH;
            var row = R(rx, y, rw, rowH - 4 * S);
            _rowRects[i] = row;
            Color ink, dim;
            if (selected)
            {
                p.Round(row, t.Sel, 9 * S);
                p.RoundFrame(row, t.Gold, 9 * S);
                p.Triangle(new Vector2(rx + 18 * S, y + rowH / 2 - 2 * S), 1, 8 * S, t.Gold);
                ink = t.SelText; dim = t.SelDim;
            }
            else
            {
                if (i % 2 == 0) p.Round(row, t.RowAlt, 9 * S);
                ink = owned ? t.Faint : t.Ink; dim = t.Dim;
            }
            if (tunerRow)
            {
                if (!selected) p.RoundFrame(row, t.Gold, 9 * S);   // featured
                DrawPixels(p, TunerArt.LargePixels, 48, 48,
                    R(rx + 36 * S, y + (rowH - 30 * S) / 2, 30 * S, 30 * S));
            }
            else
                DrawMapIcon(p, owned, R(rx + 40 * S, y + (rowH - 24 * S) / 2, 24 * S, 24 * S));
            float nameY = y + (rowH - p.LineHeight(UiTextSize.Normal)) / 2 - 2 * S;
            float nameW = p.Text(tunerRow ? "Tingle Tuner" : e.Dungeon.Name,
                rx + 82 * S, nameY, ink, UiTextSize.Normal);
            float regionRoom = rw - 82 * S - nameW - 110 * S;
            if (regionRoom > 40 * S)
                p.Text(p.Ellipsis("·  " + (tunerRow ? "call Tingle!" : e.Region), regionRoom, UiTextSize.Small),
                    rx + 96 * S + nameW, y + (rowH - p.LineHeight(UiTextSize.Small)) / 2 - 2 * S,
                    dim, UiTextSize.Small);
            if (owned)
            {
                p.Check(new Vector2(rx + rw - 72 * S, y + rowH / 2 - 2 * S), 11 * S, t.Owned);
                p.Text("owned", rx + rw - 54 * S, nameY, t.Owned, UiTextSize.Small);
            }
            else
            {
                DrawPixels(p, rowAffordable ? RupeePixels : RupeeRedPixels, 12, 18,
                    R(rx + rw - 92 * S, y + (rowH - 22 * S) / 2, 15 * S, 22 * S));
                p.Text(rowPrice.ToString(), rx + rw - 70 * S, nameY,
                    rowAffordable ? (selected ? t.SelText : t.Price) : t.Red, UiTextSize.Normal);
            }
        }
        if (RowCount > _visibleRows)
            p.TextRight($"{_scrollTop + 1}–{Math.Min(RowCount, _scrollTop + _visibleRows)} of {RowCount}",
                rx + rw - 6 * S, ry + _visibleRows * rowH + 2 * S, t.Dim, UiTextSize.Small);

        // Footer band (dark in both themes so engine hints read on it).
        float fy = py + ph - footerH;
        p.Round(R(px + 20 * S, fy, pw - 40 * S, footerH - 16 * S), t.Header, 12 * S);
        if (p.Touching)
            p.TextCentered("Tap a map to choose, tap again to buy", px + pw / 2, fy + 10 * S,
                t.Sub, UiTextSize.Small);
        else
            p.Hints(px + 40 * S, fy + 9 * S,
                ("UpDown", "choose"), ("Confirm", "buy"), ("Back", "leave"), ("PageDown", "theme"));

        // Theme pill (clickable; also PageDown/Tab).
        string themeLabel = _getTheme() == 0 ? "Theme: Parchment" : "Theme: Dark";
        float labelW = p.Measure(themeLabel, UiTextSize.Small).X;
        _themeRect = R(px + pw - 40 * S - labelW - 28 * S, fy + 5 * S, labelW + 28 * S, 30 * S);
        p.Round(_themeRect, t.Card, 15 * S);
        p.RoundFrame(_themeRect, t.Gold, 15 * S);
        p.Text(themeLabel, _themeRect.X + 14 * S, fy + 11 * S, t.Ink, UiTextSize.Small);

        if (_confirming) DrawConfirm(p, t, S);
    }

    private void DrawConfirm(UiPainter p, Theme t, float S)
    {
        p.Fill(new Rectangle(0, 0, p.Width, p.Height), new Color(10, 18, 12) * 0.59f);
        float cw = Math.Min(520 * S, p.Width - 32 * S), ch = 300 * S;
        float cx = (p.Width - cw) / 2, cy = (p.Height - ch) / 2;
        p.Round(R(cx + 6 * S, cy + 10 * S, cw, ch), Color.Black * 0.47f, 18 * S);
        p.Round(R(cx, cy, cw, ch), t.Panel, 18 * S);
        p.RoundFrame(R(cx, cy, cw, ch), t.PanelEdge, 18 * S);
        p.RoundFrame(R(cx + 10 * S, cy + 10 * S, cw - 20 * S, ch - 20 * S), t.InnerLine, 13 * S);
        if (TunerSel)
            DrawPixels(p, TunerArt.LargePixels, 48, 48, R(cx + cw / 2 - 36 * S, cy + 22 * S, 72 * S, 72 * S));
        else
            DrawMapIcon(p, owned: false, R(cx + cw / 2 - 36 * S, cy + 22 * S, 72 * S, 72 * S));
        p.TextCentered(TunerSel ? "Buy the Tingle Tuner?" : $"Buy the {Sel.Dungeon.Name} map?",
            cx + cw / 2, cy + 104 * S, t.Ink, UiTextSize.Large);
        p.TextCentered(TunerSel
                ? "Call Tingle to your side! A second player flies him and drops bombs."
                : $"Clears the fog around the {Sel.Region}.",
            cx + cw / 2, cy + 146 * S, t.Dim, UiTextSize.Small);
        DrawPixels(p, RupeePixels, 12, 18, R(cx + cw / 2 - 84 * S, cy + 178 * S, 20 * S, 30 * S));
        float w1 = p.Text(SelPrice.ToString(), cx + cw / 2 - 56 * S, cy + 178 * S, t.Price, UiTextSize.Large);
        p.Text($"→  {Game.Link.Rupees - SelPrice} left", cx + cw / 2 - 56 * S + w1 + 18 * S,
            cy + 184 * S, t.Dim, UiTextSize.Small);

        _buyRect = R(cx + 56 * S, cy + ch - 68 * S, 190 * S, 44 * S);
        _notYetRect = R(cx + cw - 246 * S, cy + ch - 68 * S, 190 * S, 44 * S);
        DrawButton(p, _buyRect, "Buy it!", _confirmYes, t, S);
        DrawButton(p, _notYetRect, "Not yet", !_confirmYes, t, S);
    }

    private void DrawButton(UiPainter p, Rectangle r, string label, bool chosen, Theme t, float S)
    {
        p.Round(r, chosen ? t.Header : t.Card, 12 * S);
        p.RoundFrame(r, t.Gold, 12 * S);
        if (chosen) p.Ringed(r);
        p.TextCentered(label, r.Center.X, r.Y + (r.Height - p.LineHeight(UiTextSize.Normal)) / 2,
            chosen ? t.HeaderText : t.Ink, UiTextSize.Normal);
    }

    private static Rectangle R(float x, float y, float w, float h) =>
        new((int)MathF.Round(x), (int)MathF.Round(y),
            Math.Max(1, (int)MathF.Round(w)), Math.Max(1, (int)MathF.Round(h)));

    private static void Corner(UiPainter p, float x, float y, int dx, int dy, Theme t, float S)
    {
        p.Line(new Vector2(x, y + 18 * dy * S), new Vector2(x, y), 3 * S, t.Gold);
        p.Line(new Vector2(x, y), new Vector2(x + 18 * dx * S, y), 3 * S, t.Gold);
        p.Disc(new Vector2(x + 22 * dx * S, y + 22 * dy * S), 3 * S, t.Gold);
    }

    private static void DrawPixels(UiPainter p, uint[] px, int w, int h, Rectangle dest) =>
        p.Pixels(w, h, px, dest);

    // Portrait/medallion frames cropped from the baked fan-sheet strips.
    private static uint[] _standingPx, _balloonPx;
    private static uint[] StandingPixels =>
        _standingPx ??= ArtData.Standing.Crop(0, 0, 24, 24).GetPixels();
    private static uint[] BalloonPixels =>
        _balloonPx ??= ArtData.Balloon.Crop(4 * 32, 0, 32, 40).GetPixels();

    /// <summary>The game's OWN dungeon-map graphic, decoded at runtime
    /// from the player's game data (ReceiptIcon: the picture Link holds up
    /// when he gets a map) — no Nintendo asset ships in the package, so
    /// this is catalogue-clean. Normalized to 16x16; null if unavailable,
    /// callers fall back to the code-drawn scroll.</summary>
    private static ModImage _gameMapIcon;
    private static bool _gameMapTried;
    internal static ModImage GameMapIcon()
    {
        if (_gameMapTried) return _gameMapIcon;
        _gameMapTried = true;
        try
        {
            var icon = Game.Items.ReceiptIcon(ReceiptId.Map);
            if (icon == null) return null;
            _gameMapIcon = icon.Width == 16 && icon.Height == 16 ? icon
                : ModImage.Compose(16, 16,
                    (icon, 0, 0, icon.Width, icon.Height,
                     (16 - icon.Width) / 2, (16 - icon.Height) / 2, false, false));
        }
        catch { _gameMapIcon = null; }
        return _gameMapIcon;
    }

    private static uint[] _mapPx, _mapOwnedPx;
    private static void DrawMapIcon(UiPainter p, bool owned, Rectangle dest)
    {
        var icon = GameMapIcon();
        if (icon == null)
        {
            DrawPixels(p, owned ? ScrollOwnedPixels : ScrollPixels, 24, 16, dest);
            return;
        }
        if (owned)
        {
            // Greyed: desaturate + dim the game's own pixels.
            _mapOwnedPx ??= icon.Recolor(c =>
            {
                uint a = c >> 24; if (a == 0) return 0;
                uint b = c & 0xFF, g = (c >> 8) & 0xFF, r = (c >> 16) & 0xFF;
                uint grey = (uint)((r * 30 + g * 59 + b * 11) / 100 * 0.75);
                return (a << 24) | (grey << 16) | (grey << 8) | grey;
            }).GetPixels();
            DrawPixels(p, _mapOwnedPx, 16, 16, dest);
        }
        else
        {
            _mapPx ??= icon.GetPixels();
            DrawPixels(p, _mapPx, 16, 16, dest);
        }
    }

    // Code-drawn icons (no new art assets): rupee 12x18, scroll 24x16
    // (scroll is only the fallback if the game's map icon is unavailable).
    private static uint[] _rupee, _rupeeRed, _scroll, _scrollOwned;
    // Palettes are 0xAABBGGRR: edge, light, body, dark, shine, facet line.
    private static uint[] RupeePixels => _rupee ??= MakeRupee(
        0xFF204A12, 0xFFA4E892, 0xFF68C440, 0xFF3E8A20, 0xFFF0FFEB, 0xFF306E1C);
    private static uint[] RupeeRedPixels => _rupeeRed ??= MakeRupee(
        0xFF18125A, 0xFF9696FA, 0xFF4840E2, 0xFF2C24A8, 0xFFEBEBFF, 0xFF281E96);
    private static uint[] ScrollPixels => _scroll ??= MakeScroll(0xFFCDF0FA, 0xFF3496C6, 0xFF326E96);
    private static uint[] ScrollOwnedPixels => _scrollOwned ??= MakeScroll(0xFF8CA096, 0xFF6E96A8, 0xFF507882);

    // A proper rupee: elongated hexagonal gem, pointed top and bottom,
    // vertical sides, inner facet hexagon, light left / dark right.
    // Hand-placed 12x18 pixel map (E edge, L light, B body, D dark,
    // S shine, F inner facet line).
    private static readonly string[] RupeeMap =
    {
        "......E.....",
        ".....EBE....",
        "....ELBBE...",
        "...ELLFBBE..",
        "..ELLFBFBBE.",
        "..EBFSBBFDE.",
        "..EBFSBBFDE.",
        "..EBFLBBFDE.",
        "..EBFLBBFDE.",
        "..EBFLBBFDE.",
        "..EBFLBBFDE.",
        "..EBFLBBFDE.",
        "..EBBFBFBDE.",
        "..EBBBFDDDE.",
        "...EBBDDDE..",
        "....EBDDE...",
        ".....EDE....",
        "......E.....",
    };

    private static uint[] MakeRupee(uint edge, uint light, uint body,
        uint dark, uint shine, uint facet)
    {
        var px = new uint[12 * 18];
        for (int y = 0; y < 18; y++)
            for (int x = 0; x < 12; x++)
                px[y * 12 + x] = RupeeMap[y][x] switch
                {
                    'E' => edge,
                    'L' => light,
                    'B' => body,
                    'D' => dark,
                    'S' => shine,
                    'F' => facet,
                    _ => 0,
                };
        return px;
    }

    private static uint[] MakeScroll(uint body, uint edge, uint ink)
    {
        var px = new uint[24 * 16];
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 24; x++)
            {
                bool roll = x < 3 || x > 20;
                if (roll && (y < 1 || y > 14)) continue;
                if (!roll && (y < 2 || y > 13)) continue;
                uint c = roll ? edge : body;
                if ((y == 5 || y == 8 || y == 11) && x >= 6 && x <= 17) c = ink;
                if (y == 8 && x == 12) c = 0xFF2828C0;   // the X (red)
                px[y * 24 + x] = c;
            }
        return px;
    }
}
