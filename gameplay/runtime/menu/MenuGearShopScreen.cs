// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Disc;

namespace Xeno.Menu;

/// <summary>What the Gear merchant's first screen shows: the arc cursor (work+336h: 0 Exit, 1 Sell, 2 Buy, 3 Tune-up), the
/// pilot's Gear (801d9084 = record +a0h of the first character the merchant lists) with its name and the Gear record's HP
/// (+60h), maximum HP (+64h), fuel (+38h), maximum fuel (+3ah) and weight (+68h).</summary>
public sealed record MenuGearShopView(int Cursor, int Gear, uint Hp, uint MaxHp, uint Fuel, uint MaxFuel, uint Weight, int? Option = null, bool ArcUndimmed = false);

/// <summary>
/// The Gear merchant (menu mode 5: kernel directory 16 file 8 at 801c5000, entry 801ce024), linked by its frame routine
/// 801cc1c4 through the element list 801cb3d0 into its 16-entry menu table (entry 4 at +80h): the text items (801cabe0 ->
/// 801ca7e4), the cursor (801c959c = the main menu's 801ce338), the L1 / R1 marks (801c962c), the arc (801cac20 = 801cec40,
/// built by 801cd838 = 801e8978), the Gear's panel (801ce82c: name, labels, figures) and the merchant's mark (801c94cc of
/// [work+454h]+80h). The Gear itself (801ce7e0 -> the field mecha module's 801e7d14) goes into the frame's 400h-entry table
/// by depth, beneath the menu table, and is drawn by the Gear rig, not here. The routines the main menu also has are the
/// same code at other addresses (menudraw4's gear-vs-main.txt), so they are drawn by the one implementation with this
/// program's tables.
/// </summary>
public static class MenuGearShopScreen
{
    /// <summary>The arc (801d6980: four (orb, label) pairs: Exit, Sell, Buy, Tune-up) and the cursor places (801c6250's x
    /// words 801d6bfc, y words 801d6c20).</summary>
    public const uint ArcTable = 0x801d6980, CursorX = 0x801d6bfc, CursorY = 0x801d6c20;
    public const int Entries = 4, Buy = 2;
    /// <summary>The text items (801cdd74: 801cce90(4, work+6e0h, 801d6a20, [work+33ch]+ch), the merchant's 801cbc88), placed
    /// by 801ccee8 (the merchant's 801cbcf0) beside the cursor with the offsets at 801d6a30.</summary>
    public const uint ItemTexts = 0x801d6a20, ItemOffsets = 0x801d6a30;
    public const int Items = 4, ItemRowBase = 2;
    /// <summary>801ce1d0: the L1 / R1 marks, glyphs 164h and 165h at (801d6fd0[i], 64h).</summary>
    public const uint MarkX = 0x801d6fd0;
    /// <summary>801cf448: the panel's fourteen label glyphs (halfwords 801d708c) at (801d70a8[i], 801d70c4[i]) and the figures'
    /// places (halfword pairs 801d70e0: HP, maximum HP, fuel, maximum fuel, weight).</summary>
    public const uint Labels = 0x801d708c, LabelX = 0x801d70a8, LabelY = 0x801d70c4, Figures = 0x801d70e0;
    /// <summary>The name strip of 801cf38c (the Gear's name, name slot gear + bh, rendered by 80034eac and loaded at (180h, 48h),
    /// 28h x dh words) and the packet 801c7340 sets over it: x 10h..70h, y 20h..2dh, texels (0, 48h)..(60h, 55h).</summary>
    public const int NameX = 0x180, NameY = 0x48, NameWords = 0x28;

    /// <summary>The options of each entry (801d69a0: rows of four (orb, label) pairs, ffffh absent, row = the main cursor;
    /// 801cda0c builds them as the main menu's 801e8b4c), their text items (801d5828: 801cce90 over 801d6a24 + 4 for Tune-up,
    /// placed by 801ccee8 with the offsets 801d6a40 + 10h for Tune-up, cursor places from index 4).</summary>
    public const uint OptionTable = 0x801d69a0, OptionTexts = 0x801d6a24, OptionOffsets = 0x801d6a40;
    public const int OptionPlaces = 4, TuneUp = 3;

    /// <summary>The options of entry <paramref name="entry"/>: the row's pairs up to the first ffffh (801cc528's count, work+33ah).</summary>
    public static int OptionCount(MenuProgram program, int entry)
    {
        int count = 0;
        while (count < 4 && program.Word(OptionTable + (uint)(entry * 32 + count * 8)) != 0xffff) count++;
        return count;
    }

    /// <summary>
    /// The first screen (801cde18's frames) or, with <see cref="MenuGearShopView.Option"/>, an entry's options (801d58e4's
    /// frames): the text item of the cursor's entry or option (801ca7e4), the cursor (801c959c at the entry's place, or the
    /// option's place + 4), the L1 / R1 marks (801c962c), the arc (801cac20; dimmed while the options show: semi-transparent,
    /// raw off at 20h, additive, as the main menu's 801ceca8), the options (801cb2e8 = 801cf308: labels, then orbs), the
    /// Gear's panel and the merchant's mark.
    /// </summary>
    /// <param name="returning">The frames after a sub-screen's list returns (801d5b78..): 0 or 1, 801d5b80's and 801d5b90's
    /// frames (the cursor's draw mode alone, no text item, marks or options: [33ch]+3, +4, +ah, +ch clear); 2, the options'
    /// loop's first (801d5ba8 set +3, +4, +ah; the text item, +ch, follows a frame later); null, none of these.</param>
    /// <param name="marks">The L1 / R1 marks (801c962c: [33ch]+53h with two pilots or more listed, 801d6fd8). 801cfc60's
    /// option clears +53h (801d5b00); the options' loop sets it after a frame that left the camera still ([work+329h] 0, 801d5928).</param>
    public static void Main(MenuProgram program, XenoFont font, MenuGearShopView view, MenuOrderTable table, MenuGearShopDecorations? decorations = null, int? returning = null, bool marks = true)
    {
        if (returning is < 2)
        {
            table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
            MenuMainScreen.Arc(program, view.Cursor, packet => table.AddElement(MenuArcs.Faded(packet, 0x20)), Entries, ArcTable);
            if (decorations is { Linked: true }) decorations.Draw(program, table.AddElement); else Panel(program, view, table.AddElement);
            program.Glyphs.Emit(table.AddElement, 0x166, 0x108, 0x18);
            return;
        }
        if (returning == 2 && view.Option is { } first) MenuMainScreen.Cursor(program, first + OptionPlaces, table.AddElement, CursorX, CursorY);
        else if (view.Option is { } option)
        {
            int shift = view.Cursor == TuneUp ? 4 : 0, place = option + OptionPlaces;
            table.AddElement(MenuShopScreen.TextItem(program, font, option, OptionTexts + (uint)shift, OptionOffsets + (uint)shift * 4, ItemRowBase, program.Word(CursorX + (uint)place * 4), program.Word(CursorY + (uint)place * 4)));
            MenuMainScreen.Cursor(program, place, table.AddElement, CursorX, CursorY);
        }
        else
        {
            // 801ca7e4: the text item of the cursor's entry ([work+33ch]+ch + item set by 801ccee8 for the cursor only).
            table.AddElement(MenuShopScreen.TextItem(program, font, view.Cursor, ItemTexts, ItemOffsets, ItemRowBase, program.Word(CursorX + (uint)view.Cursor * 4), program.Word(CursorY + (uint)view.Cursor * 4)));
            MenuMainScreen.Cursor(program, view.Cursor, table.AddElement, CursorX, CursorY);
        }
        if (marks) for (int i = 0; i < 2; i++) program.Glyphs.Emit(table.AddElement, 0x164 + i, program.Word(MarkX + (uint)i * 4), 0x64);
        if (view.Option is { } open)
        {
            MenuMainScreen.Arc(program, view.Cursor, packet => table.AddElement(MenuArcs.Faded(packet, 0x20)), Entries, ArcTable);
            MenuArcs.Options(program, 0, view.Cursor, open, OptionCount(program, view.Cursor), table.AddElement, OptionTable);
        }
        else if (view.ArcUndimmed) MenuMainScreen.Arc(program, view.Cursor, packet => table.AddElement(MenuArcs.Undimmed(packet)), Entries, ArcTable);
        else MenuMainScreen.Arc(program, view.Cursor, table.AddElement, Entries, ArcTable);
        // 801ce82c: the decorations while they are linked (+65h: retracting after a sub-screen, 801cff18), else the panel (+66h).
        if (decorations is { Linked: true }) decorations.Draw(program, table.AddElement); else Panel(program, view, table.AddElement);
        // 801c7340: the merchant's mark, glyph 166h at (108h, 18h), linked by 801c94cc([work+454h]+80h).
        program.Glyphs.Emit(table.AddElement, 0x166, 0x108, 0x18);
    }

    /// <summary>The Gear merchant's unfold: 801cd310(5, its arc table), five steps over the four entries.</summary>
    public const int UnfoldSteps = 5;

    /// <summary>
    /// The Gear merchant's opening, frame by frame: the arc unfold (801cd310 = 801e8474, two frames a step) under the panel and
    /// the merchant's mark, the cursor's draw mode alone; a frame with the two marks 164h / 165h added; then the loop
    /// (<see cref="Main"/>). Returns false while it lasts.
    /// </summary>
    public static bool Opening(MenuProgram program, XenoFont font, MenuGearShopView view, int frame, MenuOrderTable table)
    {
        if (frame > UnfoldSteps * 2) { Main(program, font, view, table); return true; }
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        if (frame == UnfoldSteps * 2) for (int i = 0; i < 2; i++) program.Glyphs.Emit(table.AddElement, 0x164 + i, program.Word(MarkX + (uint)i * 4), 0x64);
        MenuMainScreen.ArcUnfold(program, Math.Min(frame / 2 + 1, UnfoldSteps), UnfoldSteps, table.AddElement, Entries, ArcTable);
        Panel(program, view, table.AddElement);
        program.Glyphs.Emit(table.AddElement, 0x166, 0x108, 0x18);
        return false;
    }

    /// <summary>The frames the options' unfold (801cd56c) shows: <see cref="MenuArcs.OptionFrames"/>.</summary>
    public static int OptionFrames(int count) => MenuArcs.OptionFrames(count);

    /// <summary>
    /// Confirm on an entry: a frame with the arc dimmed and nothing else of the cursor's (no text item, the cursor's draw mode
    /// alone), then 801cd56c(variant): round k = 1, 2, ... builds the orbs of options 0..k-1 (two frames), then their labels
    /// (two frames), each at (a0h, 96h), linked as the settled options (labels, then orbs: 801cb2e8); the round that meets an
    /// absent option (ffffh) shows no frame. <paramref name="frame"/> 0 is the dimmed frame. Returns false while it lasts.
    /// </summary>
    public static bool OptionsOpening(MenuProgram program, XenoFont font, MenuGearShopView view, int count, int frame, MenuOrderTable table)
    {
        if (frame > OptionFrames(count)) { Main(program, font, view, table); return true; }
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        for (int i = 0; i < 2; i++) program.Glyphs.Emit(table.AddElement, 0x164 + i, program.Word(MarkX + (uint)i * 4), 0x64);
        MenuMainScreen.Arc(program, view.Cursor, packet => table.AddElement(MenuArcs.Faded(packet, 0x20)), Entries, ArcTable);
        MenuArcs.OptionsUnfold(program, OptionTable + (uint)(view.Cursor * 32), frame, table.AddElement);
        Panel(program, view, table.AddElement);
        program.Glyphs.Emit(table.AddElement, 0x166, 0x108, 0x18);
        return false;
    }

    /// <summary>
    /// 801ce82c's panel (while [work+33ch]+66h is set), in its link order: the name (801c7340's packet: raw off, colour 80h,
    /// page 6, the even text CLUT), the fourteen labels (+12a0h), then 801cf448's figures, each from the nine digits of
    /// 801c5298 (= 801c80b8): HP digits 4..8 per position, maximum HP 4..8 per digit drawn, fuel 5..8 per position, maximum
    /// fuel 5..8 per digit drawn, weight 4..8 per position, 8 apart.
    /// </summary>
    public static void Panel(MenuProgram program, MenuGearShopView view, Action<MenuPacket> add)
    {
        add(MenuPacket.TexturedQuad([(0x10, 0x20), (0x70, 0x20), (0x10, 0x2d), (0x70, 0x2d)], [(0, NameY), (0x60, NameY), (0, NameY + 0xd), (0x60, NameY + 0xd)],
            MenuPacket.Clut(0, 0x1d1), MenuPacket.Page(0, 0, NameX, 0), 0x808080, semi: false, raw: false));
        for (int i = 0; i < 14; i++)
            program.Glyphs.Emit(add, program.UHalf(Labels + (uint)i * 2), program.Half(LabelX + (uint)i * 2), program.Half(LabelY + (uint)i * 2));
        Figure(program, view.Hp, 4, 5, 0, true, add);
        Figure(program, view.MaxHp, 4, 5, 1, false, add);
        Figure(program, view.Fuel, 5, 4, 2, true, add);
        Figure(program, view.MaxFuel, 5, 4, 3, false, add);
        Figure(program, view.Weight, 4, 5, 4, true, add);
    }

    private static void Figure(MenuProgram program, uint value, int first, int count, int place, bool byPosition, Action<MenuPacket> add) =>
        MenuCharacterPage.Figure(program, value, first, count, program.Half(Figures + (uint)place * 4), program.Half(Figures + (uint)place * 4 + 2), byPosition, add);

    /// <summary>The text items' menu texts (801d6a20 bytes), rendered two to a strip as the merchant's.</summary>
    public static int[] ItemTextIds(MenuProgram program) => program.ByteArray(ItemTexts, Items);

    /// <summary>The option texts of entry <paramref name="entry"/> (801d6a24 + 4 for Tune-up), rendered as the first screen's.</summary>
    public static int[] OptionTextIds(MenuProgram program, int entry) => program.ByteArray(OptionTexts + (entry == TuneUp ? 4u : 0u), Items);

    /// <summary>The first screen of <paramref name="state"/>: its cursor and the pilot's Gear record.</summary>
    public static MenuGearShopView View(GearShopState state)
    {
        var gear = (state.Pilot ?? throw new InvalidOperationException("The Gear merchant has no pilot.")).Gear;
        return new(state.Selection, gear.Id, unchecked((uint)gear.Hp), unchecked((uint)gear.MaxHp), unchecked((uint)gear.Fuel), unchecked((uint)gear.MaxFuel), unchecked((uint)(gear.Weight & 0xffff)), state.Options ? state.Option : null, state.ArcUndimmed);
    }
}
