// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno.Menu;

/// <summary>A listed party member's figures as the panel reads them from the character record (save +26ch + id*a4h).</summary>
public readonly record struct MenuMember(int Character, int Hp, int MaxHp, int Ep, int MaxEp, int Level, int EtherLevel, uint ExpToNext, uint EtherExpToNext);

/// <summary>What the top level of the main menu (mode 0) shows: the three party slots (null: empty, ff), the gold
/// (save +1924h), the play-time counter (80059488, 1/60 s) and the main cursor (work +336h).</summary>
public sealed record MainMenuView(MenuMember?[] Party, uint Gold, uint PlayTicks, int Cursor);

/// <summary>
/// The menu program's drawing of its top level, in the order its frame routine links the elements (mode 0 list 801d1b20,
/// then 801d1258), each element linking its packets in its buffers' order. Every element is built at its settled place
/// (the slide-ins 801c81e0 / 801c8324 and the window openings end there).
/// </summary>
public static class MenuMainScreen
{
    /// <summary>Order-table entries: elements at +80h (entry 4), the backdrop and its draw mode at +90h (entry 8).</summary>
    public const int ElementEntry = 4, BackdropEntry = 8;

    /// <summary>The top level's windows: gold (801d28a8: 801d397c(0, d4h, b2h, 60h, 10h, 0, 0, 4, 0)) and play time
    /// (801d28fc: 801d397c(1, cch, c6h, 50h, 10h, 0, 0, 4, 0)).</summary>
    public static readonly MenuWindow[] Windows = [new(0, 0xd4, 0xb2, 0x60, 0x10), new(1, 0xcc, 0xc6, 0x50, 0x10)];

    /// <param name="undimmed">The arc as an entry's close leaves it (801cec40 undims the dimmed packets in place, see
    /// <see cref="MenuArcs.Undimmed"/>) until the cursor moves and 801e8978 builds it again.</param>
    public static void Draw(MenuProgram program, MainMenuView view, MenuOrderTable table, bool undimmed = false)
    {
        Cursor(program, view.Cursor, table.AddElement);
        for (int slot = 0; slot < 3; slot++) if (view.Party[slot] is { } member) PartySlot(program, slot, member, table.AddElement);
        Money(program, view.Gold, table.AddElement);
        PlayTime(program, view.PlayTicks, table.AddElement);
        MenuWindows.Link(program, table, Windows);
        Arc(program, view.Cursor, undimmed ? packet => table.AddElement(MenuArcs.Undimmed(packet)) : table.AddElement);
        Backdrop(table);
    }

    /// <summary>
    /// 801ce338: the cursor's draw mode (work[348h]+128h, texture page 5) then, while [work+33ch]+4 is set, the cursor glyph
    /// 108h that 801d1ee0(index) built at the index's place (x table 801e9a00, y table 801e9a2c; the merchant's 801c8e28 /
    /// 801c6060: 801d2194, 801d21b0).
    /// </summary>
    public static void Cursor(MenuProgram program, int index, Action<MenuPacket> add, uint xTable = 0x801e9a00, uint yTable = 0x801e9a2c)
    {
        CursorAt(program, program.Word(xTable + (uint)index * 4), program.Word(yTable + (uint)index * 4), add);
    }

    /// <summary>The cursor's packets (its draw mode, then glyph 108h) at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public static void CursorAt(MenuProgram program, int x, int y, Action<MenuPacket> add)
    {
        add(MenuPacket.DrawMode(5, false, false, 0));
        program.Glyphs.Emit(add, 0x108, x, y);
    }

    /// <summary>The settled origin of party slot <paramref name="slot"/> (801d29a8 slides slot s to (60h+8s, 6+38h*s)).</summary>
    public static (int X, int Y) SlotOrigin(int slot) => slot switch { 0 => (0x60, 6), 1 => (0x68, 0x3e), 2 => (0x70, 0x76), _ => throw new ArgumentOutOfRangeException(nameof(slot)) };

    /// <summary>
    /// 801d5a50(slot, character) at the slot's origin, linked by 801ce540 in buffer order: the portrait (801d4f2c: glyph
    /// 14bh + slot) and the name strip (801e920c), then the label list (801d50ec), current and maximum HP (801d51ec), current
    /// and maximum EP (801d53d0), the experience to the next level (801d55b4) and the level (801d5794).
    /// </summary>
    public static void PartySlot(MenuProgram program, int slot, MenuMember member, Action<MenuPacket> add) => PartySlotAt(program, slot, member, SlotOrigin(slot), add);

    /// <summary><see cref="PartySlot"/> at a sliding origin (801d5a50 reads the slide record's place).</summary>
    public static void PartySlotAt(MenuProgram program, int slot, MenuMember member, (int X, int Y) origin, Action<MenuPacket> add)
    {
        var (x, y) = origin;
        program.Glyphs.Emit(add, 0x14b + slot, x, y);
        add(NameStrip(program, slot, member.Character, x, y));
        // 801d50ec: 20 entries of the glyph list 801ea34c (ffffh: none), at the origin plus 801e9a78[i], 801e9ac8[i].
        for (int i = 0; i < 20; i++)
        {
            int glyph = program.Word(0x801ea34c + (uint)i * 4);
            if (glyph == 0xffff) continue;
            program.Glyphs.Emit(add, glyph, x + program.Word(0x801e9a78 + (uint)i * 4), y + program.Word(0x801e9ac8 + (uint)i * 4));
        }
        Figure(program, (uint)member.Hp, 6, 3, x, y, 0x801e9b28, byPosition: true, add);
        Figure(program, (uint)member.MaxHp, 6, 3, x, y, 0x801e9b30, byPosition: false, add);
        Figure(program, (uint)member.Ep, 7, 2, x, y, 0x801e9b38, byPosition: true, add);
        Figure(program, (uint)member.MaxEp, 7, 2, x, y, 0x801e9b40, byPosition: false, add);
        Figure(program, member.ExpToNext, 2, 7, x, y, 0x801e9b48, byPosition: true, add);
        Figure(program, (uint)member.Level, 6, 3, x, y, 0x801e9b18, byPosition: true, add);
    }

    /// <summary>
    /// The panel's figure draw (801d51ec / 801d53d0 / 801d55b4 / 801d5794): the nine digits of 801c80b8, from digit
    /// <paramref name="first"/>, each non-blank one drawn as glyph = digit at the origin plus the table's (x, y) plus 8 per
    /// digit: per digit position (right-aligned) or per digit drawn (left-aligned, the maxima).
    /// </summary>
    public static void Figure(MenuProgram program, uint value, int first, int count, int x, int y, uint table, bool byPosition, Action<MenuPacket> add) =>
        MenuCharacterPage.Figure(program, value, first, count, x + program.Word(table), y + program.Word(table + 4), byPosition, add);

    /// <summary>
    /// 801e920c: the slot's name, a 48h x dh raw-off POLY_FT4 (colour 80h) at the origin plus (801e9b58, 801e9b5c), sampling
    /// the strip 801e8da8 rendered at texture page 6 (GetTPage(0,0,180h,0)), texels (801ea578[slot]*4, 801ea5c4[slot]),
    /// through the text CLUT of the character's parity (8005940c for odd, 800595d4 for even: GetClut(0/10h, 1d1h) of 80033698).
    /// </summary>
    public static MenuPacket NameStrip(MenuProgram program, int slot, int character, int x, int y)
    {
        int left = x + program.Word(0x801e9b58), top = y + program.Word(0x801e9b5c);
        return NameQuad(left, top, program.Word(0x801ea578 + (uint)slot * 4) << 2 & 0xfc, program.Byte(0x801ea5c4 + (uint)slot * 4), character);
    }

    /// <summary>A name strip's packet: 48h x dh at (left, top), texels (u, v) of page 6, the CLUT of the character's parity.</summary>
    public static MenuPacket NameQuad(int left, int top, int u, int v, int character) =>
        MenuPacket.TexturedQuad([(left, top), (left + 0x48, top), (left, top + 0xd), (left + 0x48, top + 0xd)], [(u, v), (u + 0x48, v), (u, v + 0xd), (u + 0x48, v + 0xd)],
            MenuPacket.Clut((character & 1) * 16, 0x1d1), MenuPacket.Page(0, 0, 0x180, 0), 0x808080, semi: false, raw: false);

    /// <summary>801d28a8 -> 801d5ba4(d8h, b6h): the gold's nine digits (801c80b8), non-blank ones as glyph = digit at x + 8 per
    /// position, then the 'G' glyph 10h at x + 50h; linked by 801ce464 (count work[340h]+320h, then the 'G').</summary>
    public static void Money(MenuProgram program, uint gold, Action<MenuPacket> add)
    {
        Span<int> digits = stackalloc int[MainMenuPanel.NumberDigits]; MainMenuPanel.Number(gold, digits);
        for (int i = 0; i < MainMenuPanel.NumberDigits; i++) if (digits[i] != MainMenuPanel.Blank) program.Glyphs.Emit(add, digits[i], 0xd8 + 8 * i, 0xb6);
        program.Glyphs.Emit(add, 0x10, 0xd8 + 0x50, 0xb6);
    }

    /// <summary>801d2968 -> 801d5cf8(d0h, cah): the seven play-time digits (801c7f34) and two separators (glyph eeh), linked
    /// by 801ce464 as seven then four packets.</summary>
    public static void PlayTime(MenuProgram program, uint ticks, Action<MenuPacket> add)
    {
        Span<int> digits = stackalloc int[MainMenuPanel.TimeDigits]; MainMenuPanel.TimeOfPlay(ticks, digits);
        int[] columns = [0, 8, 16, 32, 40, 56, 64];
        for (int i = 0; i < MainMenuPanel.TimeDigits; i++) program.Glyphs.Emit(add, digits[i], 0xd0 + columns[i], 0xca);
        program.Glyphs.Emit(add, 0xee, 0xd0 + 24, 0xca);
        program.Glyphs.Emit(add, 0xee, 0xd0 + 48, 0xca);
    }

    /// <summary>The top level's arc: seven (orb, label) pairs at 801ea19c (Exit .. Status).</summary>
    public const uint ArcTable = 0x801ea19c;

    /// <summary>
    /// 801e8978(entries, cursor, table): each entry drawn at (a0h, 96h) as its orb glyph (+dh for the cursor's entry) into
    /// the orb buffer and its label glyph into the label buffer; 801cec40 links the labels, then the orbs. The glyphs carry
    /// their places on the arc.
    /// </summary>
    /// <remarks><paramref name="extra"/>: an entry after the table's (the title's added Settings, see
    /// <see cref="MenuTitleScreen"/>), its label linked after the labels and its orb after the orbs.</remarks>
    /// <param name="raise">Lines the whole arc is drawn above its place (the title's four rows, see <see cref="MenuTitleScreen"/>).</param>
    public static void Arc(MenuProgram program, int cursor, Action<MenuPacket> add, int entries = 7, uint table = ArcTable,
        (Action<Action<MenuPacket>> Labels, Action<Action<MenuPacket>, bool> Orb)? extra = null, int raise = 0)
    {
        for (int entry = 0; entry < entries; entry++) program.Glyphs.Emit(add, program.Word(table + (uint)entry * 8 + 4), 0xa0, 0x96 - raise);
        extra?.Labels(add);
        for (int entry = 0; entry < entries; entry++) program.Glyphs.Emit(add, program.Word(table + (uint)entry * 8) + (entry == cursor ? 0xd : 0), 0xa0, 0x96 - raise);
        extra?.Orb(add, cursor == entries);
    }

    /// <summary>
    /// 801e8474(steps, table) at step <paramref name="step"/> (1-based; each step is shown for two frames, 801c7bf4 twice):
    /// the orbs of entries 0..step-1 rebuilt unselected (not on the last step, which keeps the previous ones) and the labels
    /// of entries 0..step-2, each glyph at (a0h, 96h), linked as the settled arc (labels, then orbs).
    /// </summary>
    public static void ArcUnfold(MenuProgram program, int step, int steps, Action<MenuPacket> add, int entries = 7, uint table = ArcTable)
    {
        int orbs = Math.Min(step == steps ? step - 1 : step, entries), labels = Math.Min(step - 1, entries);
        for (int entry = 0; entry < labels; entry++) program.Glyphs.Emit(add, program.Word(table + (uint)entry * 8 + 4), 0xa0, 0x96);
        for (int entry = 0; entry < orbs; entry++) program.Glyphs.Emit(add, program.Word(table + (uint)entry * 8), 0xa0, 0x96);
    }

    /// <summary>801d2e88: the top level's unfold, 801e8474(8, 801ea19c): eight steps over its seven entries.</summary>
    public const int UnfoldSteps = 8;

    /// <summary>
    /// 801d29a8(1, 0) -> 801c81e0(x0, y0, x1, y1, 8, slot), as its call sites give the paths: slot 0 (100h, 86h) to (60h, 6),
    /// slot 1 (108h, 3eh) to (68h, 3eh), slot 2 (110h, -ah) to (70h, 76h).
    /// </summary>
    public static (int X0, int Y0, int X1, int Y1) SlideOf(int slot) => slot switch { 0 => (0x100, 0x86, 0x60, 6), 1 => (0x108, 0x3e, 0x68, 0x3e), 2 => (0x110, -0xa, 0x70, 0x76), _ => throw new ArgumentOutOfRangeException(nameof(slot)) };

    /// <summary>
    /// 801c81e0 / 801c8324: the major axis steps 100h (8.8) a unit, the other |d minor| * 100h / |d major|; each call adds
    /// <paramref name="speed"/> steps toward the end. 801d5a50 places the panel at the start plus each accumulator / 100h
    /// (rounded toward zero) after <paramref name="calls"/> calls. Done once the major axis has passed its end (801c8418).
    /// </summary>
    public static ((int X, int Y) Place, bool Done) Slide((int X0, int Y0, int X1, int Y1) path, int speed, int calls)
    {
        var (x0, y0, x1, y1) = path;
        int dx = Math.Abs(x1 - x0), dy = Math.Abs(y1 - y0);
        int stepX, stepY;
        if (dx >= dy) { stepX = 0x100; stepY = (dy << 8) / dx; } else { stepY = 0x100; stepX = (dx << 8) / dy; }
        int accX = calls * speed * stepX * (x1 < x0 ? -1 : 1), accY = calls * speed * stepY * (y1 < y0 ? -1 : 1);
        int x = x0 + accX / 256, y = y0 + accY / 256;
        bool done = stepX == 0x100 ? (x1 < x0 ? x < x1 : x1 < x) : (y1 < y0 ? y < y1 : y1 < y);
        return ((x, y), done);
    }

    /// <summary>The frames 801d29a8's slide loop shows: panels built, a frame, every listed slot advanced, until one is done.</summary>
    public static int SlideFrames(MainMenuView view)
    {
        for (int calls = 1; calls < 1000; calls++)
            for (int slot = 0; slot < 3; slot++)
                if (view.Party[slot] != null && Slide(SlideOf(slot), 8, calls).Done) return calls;
        throw new InvalidOperationException("The party panels never finish sliding.");
    }

    /// <summary>
    /// The top level's opening, frame by frame (801d2dxx after the strips): the arc unfold (two frames a step); the panels'
    /// slide (801d29a8(1, 0)); then a frame with the panels settled, the gold window (801d28a8) and window slot 1 already
    /// flagged (801d2c98) though the play-time window is built only after that frame (801d28fc), so its slot links its
    /// unbuilt packets (<see cref="MenuWindows.Unbuilt"/>); a frame with the play-time window; then the loop
    /// (<see cref="Draw"/>: the cursor glyph and the selected orb). Returns false while the opening lasts.
    /// </summary>
    /// <summary>The frames <see cref="Opening"/> shows before the loop.</summary>
    public static int OpeningFrames(MainMenuView view) => UnfoldSteps * 2 + SlideFrames(view) + 2;

    public static bool Opening(MenuProgram program, MainMenuView view, int frame, MenuOrderTable table)
    {
        int unfold = UnfoldSteps * 2, slide = SlideFrames(view);
        if (frame >= unfold + slide + 2) { Draw(program, view, table); return true; }
        // 801ce338 without work[33ch]+4: the cursor's draw mode alone.
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        if (frame < unfold)
        {
            ArcUnfold(program, frame / 2 + 1, UnfoldSteps, table.AddElement);
            Backdrop(table); return false;
        }
        frame -= unfold;
        for (int slot = 0; slot < 3; slot++)
            if (view.Party[slot] is { } member) PartySlotAt(program, slot, member, frame < slide ? Slide(SlideOf(slot), 8, frame).Place : SlotOrigin(slot), table.AddElement);
        if (frame >= slide)
        {
            Money(program, view.Gold, table.AddElement);
            PlayTime(program, view.PlayTicks, table.AddElement);
            MenuWindows.Link(program, table, frame == slide ? [Windows[0]] : Windows);
            if (frame == slide) MenuWindows.Unbuilt(program, table, 1);
        }
        Arc(program, -1, table.AddElement);
        Backdrop(table); return false;
    }

    /// <summary>801d1258: the backdrop (work[348h]+98h, a semi-transparent POLY_F4 over 320 x 224, colour 80h, subtracted:
    /// draw mode page 46h) at entry 8, then its draw mode.</summary>
    public static void Backdrop(MenuOrderTable table)
    {
        table.Add(BackdropEntry, MenuPacket.FlatQuad([(0, 0), (320, 0), (0, 224), (320, 224)], 0x808080, semi: true));
        table.Add(BackdropEntry, MenuPacket.DrawMode(0x46, false, false, 0));
    }
}

public static class MenuViews
{
    /// <summary>A member's panel figures from the one roster record.</summary>
    public static MenuMember Member(CharacterState record) =>
        new(record.Id, (int)record.Hp, (int)record.MaxHp, (int)record.Ep, (int)record.MaxEp, record.Level, record.EtherLevel, unchecked((uint)record.PhysicalExpRemaining), unchecked((uint)record.EtherExpRemaining));
    /// <summary>The top level from the campaign and the menu's state (party slots work[33ch]+30h, cursor work+336h).</summary>
    public static MainMenuView Main(XenoWorld world, ReadOnlySpan<int> party, int cursor, uint playTicks)
    {
        var members = new MenuMember?[3];
        for (int slot = 0; slot < 3; slot++) if (party[slot] >= 0 && world.Roster.TryGet(party[slot], out var record)) members[slot] = Member(record);
        return new(members, world.Gold, playTicks, cursor);
    }
}
