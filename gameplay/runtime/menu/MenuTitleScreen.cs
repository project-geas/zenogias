// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno.Menu;

/// <summary>
/// Menu mode 2 (the title's load screen, 801c58ec): New Game, Continue and Sound on the arc (801e8474(4, 801ea1d4): three
/// (orb, label) pairs, Sound 125h, Continue 124h, New Game 123h), the cursor, over the darkened frame; linked by the mode 2
/// list 801d1be8 (cursor 801ce338, arc 801cec40; no window is open) then the backdrop 801d1258.
/// <para>
/// The port adds one entry, Settings, underneath Sound (the project owner's decisions of 2026-11-12: audiovisual packs,
/// their order and the volume; order New Game, Continue, Sound, Settings). It is drawn by the same routines as a fourth row
/// one arc step below Sound: the step is the arc's last one (Continue's place to Sound's, on the orb glyphs and the cursor
/// table alike), its orb Sound's orb glyph moved by that step (selected +dh), its cursor the cursor table's Sound place moved
/// by the step, and its label the word in the menu bundle's 8 x 8 alphabet (glyphs 10..35 'A'..'Z', 36..61 'a'..'z') at
/// Sound's label offset from its orb. The retail labels set their letters by hand (the glyph table's words: 'Attack' at
/// -12, -5, 1, 7, 14, 20); the port sets each letter's ink one column after the previous letter's ink in the menu VRAM.
/// When the fourth row would run past the 224-line frame, the whole block (orbs, labels, cursor) is raised by the fewest
/// lines that keep it inside (<see cref="Raise"/>); the retail three rows keep their shapes, moved only by that raise. The
/// Settings packets are linked after each of the arc's two lists.
/// </para>
/// </summary>
public static class MenuTitleScreen
{
    public const uint ArcTable = 0x801ea1d4;
    /// <summary>801ce338's cursor places (x table 801e9a00, y table 801e9a2c), indexed by arc entry.</summary>
    public const uint CursorX = 0x801e9a00, CursorY = 0x801e9a2c;
    public const int Entries = 3;
    /// <summary>The arc entries: 0 Sound, 1 Continue, 2 New Game (retail), 3 Settings (the port's).</summary>
    public const int Sound = 0, Continue = 1, NewGame = 2, Settings = 3;
    public const string SettingsWord = "Settings";
    /// <summary>The frame's height (320 x 224).</summary>
    public const int FrameHeight = 224;

    /// <summary>The retail load screen (three entries).</summary>
    public static void Draw(MenuProgram program, int cursor, MenuOrderTable table) => Draw(program, cursor, table, null);

    /// <summary>With <paramref name="vram"/> (the menu VRAM, for the letters' ink): the load screen with the Settings entry.</summary>
    public static void Draw(MenuProgram program, int cursor, MenuOrderTable table, MenuVram? vram)
    {
        bool settings = vram != null;
        if (cursor is < 0 or > Settings || cursor == Settings && !settings) throw new ArgumentOutOfRangeException(nameof(cursor));
        int raise = settings ? Raise(program, vram!) : 0;
        var (cx, cy) = CursorPlace(program, cursor);
        MenuMainScreen.CursorAt(program, cx, cy - raise, table.AddElement);
        MenuMainScreen.Arc(program, cursor, table.AddElement, Entries, ArcTable, vram != null ? (Labels: add => SettingsLabel(program, vram, add, raise), Orb: (add, selected) => SettingsOrb(program, add, selected, raise)) : null, raise);
        MenuMainScreen.Backdrop(table);
    }

    private static int OrbGlyph(MenuProgram program, int entry) => program.Word(ArcTable + (uint)entry * 8);
    private static int LabelGlyph(MenuProgram program, int entry) => program.Word(ArcTable + (uint)entry * 8 + 4);

    /// <summary>The arc's last step (Continue's orb to Sound's): the fourth row lies this far below Sound.</summary>
    public static (int X, int Y) Step(MenuProgram program)
    {
        var sound = program.Glyphs[OrbGlyph(program, Sound)][0]; var next = program.Glyphs[OrbGlyph(program, Continue)][0];
        return (sound.X - next.X, sound.Y - next.Y);
    }

    /// <summary>The cursor's place for an entry: the cursor table's, and for Settings Sound's place moved by the cursor table's
    /// last step (Continue's place to Sound's).</summary>
    public static (int X, int Y) CursorPlace(MenuProgram program, int entry)
    {
        int X(int e) => program.Word(CursorX + (uint)e * 4);
        int Y(int e) => program.Word(CursorY + (uint)e * 4);
        return entry == Settings ? (2 * X(Sound) - X(Continue), 2 * Y(Sound) - Y(Continue)) : (X(entry), Y(entry));
    }

    /// <summary>The Settings orb: Sound's orb glyph moved one step below it (selected +dh).</summary>
    public static void SettingsOrb(MenuProgram program, Action<MenuPacket> add, bool selected, int raise = 0)
    {
        var step = Step(program);
        program.Glyphs.Emit(add, OrbGlyph(program, Sound) + (selected ? 0xd : 0), 0xa0 + step.X, 0x96 + step.Y - raise);
    }

    /// <summary>The label's place: the fourth orb's quad origin plus Sound's label offset from its orb.</summary>
    public static (int X, int Y) SettingsLabelOrigin(MenuProgram program, int raise = 0)
    {
        var orb = program.Glyphs[OrbGlyph(program, Sound)][0]; var label = program.Glyphs[LabelGlyph(program, Sound)][0]; var step = Step(program);
        return (0xa0 + label.X + step.X, 0x96 + label.Y + step.Y - raise);
    }

    /// <summary>
    /// The lines the block is raised: how far the fourth row (orb, label, cursor) would reach past the frame's last line, or 0.
    /// </summary>
    public static int Raise(MenuProgram program, MenuVram vram)
    {
        var step = Step(program); var orb = program.Glyphs[OrbGlyph(program, Sound)][0];
        int bottom = 0x96 + step.Y + orb.Y + orb.Height;
        var (_, labelY) = SettingsLabelOrigin(program);
        foreach (char c in SettingsWord) { var letter = program.Glyphs[Letter(c)][0]; bottom = Math.Max(bottom, labelY + letter.Y + letter.Height); }
        var (cx, cy) = CursorPlace(program, Settings);
        foreach (var piece in program.Glyphs[0x108]) bottom = Math.Max(bottom, cy + piece.Y + piece.Height);
        return Math.Max(0, bottom - FrameHeight);
    }

    /// <summary>The menu alphabet's glyph of a letter (glyphs 10..35 'A'..'Z', 36..61 'a'..'z').</summary>
    public static int Letter(char c) => c is >= 'A' and <= 'Z' ? 10 + c - 'A' : c is >= 'a' and <= 'z' ? 36 + c - 'a' : throw new ArgumentException($"The menu alphabet has no glyph for '{c}'.", nameof(c));

    /// <summary>The screen rectangle an entry's orb and label cover (for pointing at it), raised with the block.</summary>
    public static (int X, int Y, int Width, int Height) EntryBounds(MenuProgram program, MenuVram vram, int entry)
    {
        int raise = Raise(program, vram); var step = entry == Settings ? Step(program) : (X: 0, Y: 0);
        var orb = program.Glyphs[OrbGlyph(program, entry == Settings ? Sound : entry)][0];
        int left = 0xa0 + step.X + orb.X, top = 0x96 + step.Y + orb.Y - raise, right = left + orb.Width, bottom = top + orb.Height;
        if (entry == Settings) { var (x, y) = SettingsLabelOrigin(program, raise); right = Math.Max(right, x + SettingsWidth(program, vram)); bottom = Math.Max(bottom, y + 8); }
        else foreach (var piece in program.Glyphs[LabelGlyph(program, entry)]) { right = Math.Max(right, 0xa0 + piece.X + piece.Width); bottom = Math.Max(bottom, 0x96 - raise + piece.Y + piece.Height); }
        return (left, top, right - left, bottom - top);
    }

    /// <summary>The letters' places: each glyph placed so its ink starts one column after the previous letter's ink.</summary>
    public static int[] LetterPlaces(MenuProgram program, MenuVram vram, out int width)
    {
        var places = new int[SettingsWord.Length]; int at = 0;
        for (int i = 0; i < SettingsWord.Length; i++)
        {
            var (first, last) = vram.Ink(program.Glyphs[Letter(SettingsWord[i])][0]);
            places[i] = at - first; at += last - first + 2;
        }
        width = at - 1; return places;
    }
    public static int SettingsWidth(MenuProgram program, MenuVram vram) { LetterPlaces(program, vram, out int width); return width; }

    public static void SettingsLabel(MenuProgram program, MenuVram vram, Action<MenuPacket> add, int raise = 0)
    {
        var (x, y) = SettingsLabelOrigin(program, raise); var places = LetterPlaces(program, vram, out _);
        for (int i = 0; i < SettingsWord.Length; i++) program.Glyphs.Emit(add, Letter(SettingsWord[i]), x + places[i], y);
    }
}
