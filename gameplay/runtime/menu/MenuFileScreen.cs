// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Disc;

namespace Xeno.Menu;

/// <summary>
/// What the File entry (801d9f98) shows before an option is chosen: the option cursor (work+338h) over the options
/// (work+33ah: Copy and Delete, Save added at a save point, 80059171 != 0), the cards the scan (801d9c84) found
/// (work[32ch]+4fe4h + port: a formatted card in the port) and each card's files in the order the scan lists them
/// (firstfile / nextfile), each as its first 200h bytes (the header 801e78c8 reads: +2 the icon type, +3 the block count,
/// +60h the icon's 16 colours, +80h.. its three 16 x 16 4-bit frames), and the icon animation step (work+4cch, 0..5,
/// advanced every 15th frame by 801d01d0).
/// </summary>
/// <para>
/// <paramref name="Ticks"/>: the calls of 801d01d0 (one a frame from the menu's start) up to the drawn frame; they step the
/// icons' animation and the chosen blocks' highlight. <paramref name="Save"/>: File / Save past its option (the block
/// choice, its question, the write and "Finished"), null before.
/// </para>
public sealed record MenuFileView(int MainCursor, int OptionCursor, int Options, bool[] Cards, byte[][][] Files, int Ticks = 1, FileSaveChoice? Save = null)
{
    /// <summary>The port's cards: its one store of fifteen files is the card in port 1 (bu00:); port 2 is empty.</summary>
    public static readonly bool[] PortCards = [true, false];
    /// <summary>The File entry over the port's card: <paramref name="files"/> are the store's files in slot order (the
    /// order a card written slot by slot lists them).</summary>
    public static MenuFileView Of(MainMenuState menu, FileScreenState file, byte[][] files, int ticks = 1, FileSaveChoice? save = null) =>
        new(menu.Cursor, file.Cursor, file.Count, PortCards, [files, []], ticks, save);
    /// <summary>The block choice over the port's card (<see cref="PortCards"/>, <paramref name="files"/> files in port 1).</summary>
    public static FileSaveChoice SaveChoice(int files) => new(PortCards, [files, 0]);

    /// <summary>work+4cch as the drawn frame reads it: 801d01d0 counts its calls in +4d0h and every fifteenth steps +4cch
    /// (0..5) after drawing.</summary>
    public int IconStep => (Ticks - 1) / 15 % 6;

    /// <summary>
    /// work+4d4h as the drawn frame reads it (801cf37c draws before 801d01d0 steps it): from 0 (801c6d5c) +4 a call while
    /// rising (+4d9h clear); above 80h it becomes 7ch and falls; below 0 it becomes 4 and rises.
    /// </summary>
    public int Highlight
    {
        get
        {
            int level = 0; bool falling = false;
            for (int i = 1; i < Ticks; i++)
            {
                if (!falling) { level += 4; if (level >= 0x81) { falling = true; level = 0x7c; } }
                else { level -= 4; if (level < 0) { falling = false; level = 4; } }
            }
            return level;
        }
    }
}

/// <summary>
/// The File entry's frame, in the link order of its mode list: the cursor (801ce338 at index 7 + option), the cards
/// (801d01d0), the dimmed arc (801cec40) and the File options (801cf308), then the backdrop (801d1258).
/// <para>
/// 801d01d0 links 801cf37c (the chosen block's highlight, block-choice mode work+4d8h = 2 only), 801cf5e4 (the used blocks'
/// icons, card 1 then card 2), 801cfb48 (the block outlines), 801cf8d8 (each present card's orb and label) and 801cff64
/// (the choice window, [work+33ch]+52h). The highlight and the window belong to the block choice and are not drawn here.
/// </para>
/// </summary>
public static class MenuFileScreen
{
    /// <summary>The File entry's options row variant (801e8b4c(0) at the main cursor's row of 801ea1ec).</summary>
    public const int OptionsVariant = 0;
    public const int Blocks = 32, BlocksPerCard = 16;

    public static void Draw(MenuProgram program, MenuFileView view, MenuOrderTable table, XenoFont? font = null) =>
        Frame(program, view, table, font, new Pieces(view.Cards, Labels: true, Cursor: true, Options: add => MenuArcs.Options(program, OptionsVariant, view.MainCursor, view.OptionCursor, view.Options, add)));

    /// <summary>How a File frame differs from the loop's while the entry opens (<see cref="Entering"/>): the cards drawn
    /// through the screen matrix (null: settled), the ports the cards element sees, the labels ([33ch]+68h), the File cursor,
    /// the options as linked, the top level's panels and windows, the scan message's window and text.</summary>
    private sealed record Pieces(bool[] Cards, bool Labels, bool Cursor, Action<Action<MenuPacket>> Options, MenuScreenMatrix? Matrix = null,
        MenuEntry.Top? Top = null, bool PlayTime = false, uint PlayTicks = 0, int WindowCalls = 0, bool Text = false);

    private static void Frame(MenuProgram program, MenuFileView view, MenuOrderTable table, XenoFont? font, Pieces pieces)
    {
        var save = view.Save;
        // A save's message (801d2f4c): the window grows (801d3b00) for its first frames, the text then shows, and the question's
        // cursor once its loop (801caa38) runs.
        int calls = save is { Message: >= 0 } ? save.MessageShown + 1 : 0, opened = MenuWindows.OpeningCalls(MessageWindow);
        if (save != null && opened + 2 != FileSaveChoice.MessageOpening) throw new InvalidOperationException("801d2f4c's frames disagree with its window's opening.");
        int message = save?.Message ?? (pieces.Text ? ScanMessage : -1);
        var windowCalls = save != null ? (calls < opened ? calls : 0) : pieces.WindowCalls;
        bool text = save == null ? message >= 0 : message >= 0 && calls > opened;
        // 801d11f0: the message window's three text records (801d2f4c).
        if (text) MessageLines(program, font ?? throw new ArgumentNullException(nameof(font)), message, table.AddElement);
        // 801ce3c8: the small cursors while [33ch]+2fh is set (801d22f4(0) at Save, cleared by Yes, 801cc1a4).
        // The Yes's frame (801cc1a4 cleared +2fh's question cursor; the block cursor and the chosen card's orb stay a frame).
        bool choosing = save is { Stage: FileSaveStage.Blocks or FileSaveStage.Question } or { Stage: FileSaveStage.Writing, WritingShown: 0 };
        if (choosing)
        {
            table.AddElement(BlockCursor(program, FileSaveChoice.Block(save!.Position)));
            if (save!.Stage == FileSaveStage.Question && save.MessageOpen) table.AddElement(SmallCursor(program, save.Yes ? 2 : 3));
        }
        // 801ce338: the cursor's draw mode; the File cursor itself only before an option is chosen (801d22c4 clears +4).
        if (save == null && pieces.Cursor) MenuMainScreen.Cursor(program, 7 + view.OptionCursor, table.AddElement);
        else table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        // 801d01d0: the cards element, through the screen matrix while the entry's zoom runs.
        var cards = pieces.Matrix?.Through(table.AddElement) ?? table.AddElement;
        if (save != null) Highlight(program, save, view.Highlight, cards);
        for (int card = 0; card < 2; card++) Icons(view, card, cards, program);
        BlockOutlines(program, pieces.Cards, cards, save);
        if (pieces.Labels) CardLabels(program, pieces.Cards, cards, choosing ? FileSaveChoice.Block(save!.Position) / BlocksPerCard : -1);
        if (save is { Stage: FileSaveStage.Writing or FileSaveStage.Finished } && save.WritingFill >= 0)
            Progress(program, save.Stage == FileSaveStage.Finished, cards, save.WritingFill, Accessing(view.Ticks));
        if (pieces.Top is { } top) MenuEntry.Panels(program, top, table.AddElement);
        MenuEntry.Money(program, pieces.Top, table.AddElement);
        if (pieces.PlayTime) MenuMainScreen.PlayTime(program, pieces.PlayTicks, table.AddElement);
        var windows = new System.Collections.Generic.List<MenuWindow>();
        if (pieces.Top is { Gold: true }) windows.Add(MenuMainScreen.Windows[0]);
        if (pieces.PlayTime) windows.Add(MenuMainScreen.Windows[1]);
        if (message >= 0 || windowCalls > 0)
            windows.Add(windowCalls > 0 && windowCalls < opened ? MenuWindows.Grown(MessageWindow, windowCalls) : MessageWindow);
        MenuWindows.Link(program, table, windows, pieces.Matrix);
        MenuArcs.Dimmed(program, view.MainCursor, table.AddElement);
        pieces.Options(table.AddElement);
        MenuMainScreen.Backdrop(table);
    }

    /// <summary>801d9c84's message (801d2f4c(20h)): the card check shown while the entry scans the ports.</summary>
    public const int ScanMessage = 0x20;

    /// <summary>
    /// The File entry's opening frame by frame (801d9f98 from the top level's Confirm), <paramref name="frame"/> 0 the first:
    /// <list type="number">
    /// <item>801da038: the top level with the arc dimmed.</item>
    /// <item>[32ch]+4fe4h/4fe5h set (both ports drawn as present, no labels: [33ch]+68h clear), 801d1e80 and 801d29a8(0, 0):
    /// the panels slide out while the screen matrix zooms in; the cards element through it.</item>
    /// <item>801d2cb4: a frame without panels or the gold window; 801e86c8(0): the options unfold (the play-time window still
    /// linked); then [33ch]+21h cleared (801da14c): the play time and its window go.</item>
    /// <item>801d9c84: 801d2f4c(20h) opens window slot 2 growing (801d3b00, through the screen matrix: +714h) while 801d2fd8
    /// shows frames until it is open, then its text and two frames (801d3274, 801d327c); 801d9cb4 waits for the zoom (work+329h);
    /// frames at 801d9cec and 801c8968 (801d9b08); 801d9dac sets [32ch]+4fe6h = 2 and the frame routine's card poll writes
    /// the scan's ports into +4fe4h/4fe5h by the frame at 801d9dc4; 801d9dbc's and 801d9dc4's frames; 801c93a8's frame;
    /// 801d32b4 closes the window (801d4ea0(2)) with a frame; [33ch]+68h set: the labels; 801c93a8's loop, whose second frame
    /// shows the option cursor.</item>
    /// </list>
    /// Returns true once the loop's frame is drawn.
    /// </summary>
    public static bool Entering(MenuProgram program, MainMenuView main, MenuFileView view, int frame, MenuOrderTable table, XenoFont font, MenuScreenMatrix? start = null)
    {
        int slide = MenuEntry.SlideOutFrames(main), gold = 1 + slide, opening = gold + MenuArcs.OptionFrames(view.Options) + 1;
        int open = opening + MenuWindows.OpeningCalls(MessageWindow), text = open, scanned = text + 2 + 3, closed = scanned + 2, labelled = closed + 1;
        if (frame > labelled) { Draw(program, view, table, font); return true; }
        uint row = 0x801ea1ec + (uint)((OptionsVariant + view.MainCursor) * 32);
        bool[] both = [true, true];
        Action<Action<MenuPacket>> options = frame < opening ? add => MenuArcs.OptionsUnfold(program, row, frame - gold, add)
            : add => MenuArcs.Options(program, OptionsVariant, view.MainCursor, -1, view.Options, add);
        var matrix = MenuEntry.Matrix(frame, 1, start);
        var pieces = new Pieces(frame < scanned ? both : view.Cards, Labels: frame >= labelled, Cursor: false, options, frame >= 1 ? matrix : null,
            Top: frame < gold ? new MenuEntry.Top(main, Math.Max(0, frame - 1), frame >= 1, true) : null, PlayTime: frame < opening, PlayTicks: main.PlayTicks,
            WindowCalls: frame >= opening && frame < closed ? frame - opening + 1 : 0, Text: frame >= text && frame < closed);
        if (frame == 0) { TopFrame(program, main, table); return false; }
        Frame(program, view with { Save = null }, table, font, pieces);
        return false;
    }

    /// <summary>
    /// File closing (Cancel in its loop), frame by frame from its first frame: a frame of the loop without the File cursor's glyph
    /// and the card labels ([33ch]+4 and +68h cleared); then 801d1eb0 and 801d29a8(1, ..): the cards' outlines through the
    /// screen matrix zooming out while the panels slide back in, the options as linked (the option cursor's orb lit); the
    /// slide's last frame with the gold window; then the top level (true: <paramref name="top"/> draws it).
    /// </summary>
    public static bool Closing(MenuProgram program, MainMenuView main, MenuFileView view, int frame, MenuOrderTable table, XenoFont font, Action<MenuOrderTable> top)
    {
        Action<Action<MenuPacket>> options = add => MenuArcs.Options(program, OptionsVariant, view.MainCursor, view.OptionCursor, view.Options, add);
        if (frame == 0) { Frame(program, view with { Save = null }, table, font, new Pieces(view.Cards, Labels: false, Cursor: false, options)); return false; }
        if (MenuEntry.Closing(main, frame - 1) is not { } shown) { top(table); return true; }
        // The slide's last frame (the gold window back): [33ch]+21h set again, the play time and its window.
        Frame(program, view with { Save = null }, table, font, new Pieces(view.Cards, Labels: false, Cursor: false, options, MenuEntry.Closing(frame - 1), Top: shown,
            PlayTime: shown.Gold, PlayTicks: main.PlayTicks));
        return false;
    }

    /// <summary>801da038's frame: the top level with the arc dimmed (the File cursor's draw mode only).</summary>
    private static void TopFrame(MenuProgram program, MainMenuView main, MenuOrderTable table)
    {
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        MenuEntry.Panels(program, new MenuEntry.Top(main, 0, true, true), table.AddElement);
        MenuMainScreen.Money(program, main.Gold, table.AddElement);
        MenuMainScreen.PlayTime(program, main.PlayTicks, table.AddElement);
        MenuWindows.Link(program, table, MenuMainScreen.Windows);
        MenuArcs.Dimmed(program, main.Cursor, table.AddElement);
        MenuMainScreen.Backdrop(table);
    }

    /// <summary>801d2f4c's window: 801d397c(2, 7ah, 96h, bch, 40h, opening, screen matrix, entry 4, no ornament).</summary>
    public static readonly MenuWindow MessageWindow = new(2, 0x7a, 0x96, 0xbc, 0x40, ScreenMatrix: true);

    /// <summary>
    /// 801d2f4c(message): lines message .. message + 2 (80033728 over the menu texts), each rendered by 80034eac into its
    /// record's strip (lines 0/1 and 2/3 share one, <see cref="MenuVram.MessageLines"/>) and placed by 801e7c50(record, line,
    /// 0, 0) / 801e920c / 801c851c: page 5, the CLUT of the line's parity, texels (0, 4eh + (line/2)*dh) to + (width, dh), at
    /// (84h, a0h + 10h*line); the width is the renderer's return.
    /// </summary>
    public static void MessageLines(MenuProgram program, XenoFont font, int message, Action<MenuPacket> add, int left = 0x84, int top = 0xa0)
    {
        for (int line = 0; line < 3; line++)
        {
            int width = MessageWidth(program, font, message + line), v = 0x4e + line / 2 * 0xd, x = left, y = top + 0x10 * line;
            add(MenuPacket.TexturedQuad([(x, y), (x + width, y), (x, y + 0xd), (x + width, y + 0xd)], [(0, v), (width, v), (0, v + 0xd), (width, v + 0xd)],
                MenuPacket.Clut((line & 1) * 16, 0x1d1), MenuPacket.Page(0, 0, 0x140, 0), 0x808080, semi: false, raw: false));
        }
    }

    /// <summary>80034eac's return for a menu text (the advance the renderer drew).</summary>
    public static int MessageWidth(MenuProgram program, XenoFont font, int text)
    {
        var encoded = BattleInterfaceSource.Entry(XenoDisc.Unpack(program.Bundle[3]), text) ?? throw new System.IO.InvalidDataException($"Menu text {text:x} is missing.");
        LabelRaster.Cells(font, encoded, null, out int width);
        return width;
    }

    /// <summary>
    /// The small cursor <paramref name="index"/> of 801d22f4(0): glyph 108h at half scale (800h) at (801e9a58[i], 801e9a68[i]).
    /// </summary>
    public static MenuPacket SmallCursor(MenuProgram program, int index, uint xTable = 0x801e9a58, uint yTable = 0x801e9a68)
    {
        MenuPacket? packet = null;
        program.Glyphs.Emit(p => packet = p, 0x108, program.Word(xTable + (uint)index * 4), program.Word(yTable + (uint)index * 4), 0x800);
        return packet ?? throw new System.IO.InvalidDataException("The cursor glyph has no quad.");
    }

    /// <summary>Small cursor 0 placed on a block every frame (801c9930, while [428h]+144h): corners (x+8, y-6), (x+18h, y-6),
    /// (x+8, y+ah), (x+18h, y+ah) from the block's place.</summary>
    public static MenuPacket BlockCursor(MenuProgram program, int block)
    {
        var words = (uint[])SmallCursor(program, 0).Words.Clone();
        var (x, y) = BlockOrigin(program, block);
        (int X, int Y)[] corners = [(x + 8, y - 6), (x + 0x18, y - 6), (x + 8, y + 0xa), (x + 0x18, y + 0xa)];
        for (int i = 0; i < 4; i++) words[1 + 2 * i] = PsxMath.PackPoint(corners[i].X, corners[i].Y);
        return new MenuPacket(words);
    }

    /// <summary>Whether block <paramref name="block"/> is among the chosen (801cf37c / 801cfb48): it holds the chosen block's
    /// file, or it is the chosen block itself when that is free.</summary>
    private static bool Chosen(FileSaveChoice save, int block)
    {
        int chosen = FileSaveChoice.Block(save.Position), file = save.ChosenFile;
        return save.FileAt(block) == file && (file != FileSaveChoice.Free || block == chosen);
    }

    /// <summary>
    /// 801cf37c (block-choice mode work+4d8h = 2): over each chosen block a semi-transparent POLY_F4 of grey level work+4d4h
    /// (the block's quad through the settled projection), then its draw mode (page 45h: page 5, subtractive).
    /// </summary>
    public static void Highlight(MenuProgram program, FileSaveChoice save, int level, Action<MenuPacket> add)
    {
        for (int block = 0; block < Blocks; block++)
        {
            if (!Chosen(save, block)) continue;
            var (x, y) = BlockOrigin(program, block);
            add(MenuPacket.FlatQuad([(x, y), (x + 16, y), (x, y + 16), (x + 16, y + 16)], level * 0x010101, semi: true));
            add(MenuPacket.DrawMode(0x45, false, false, 0));
        }
    }

    /// <summary>
    /// 801cff64 while [33ch]+52h is set: "accessing memory card..." (glyph 161h at (a0h, 64h) into [44ch]+3f0h; see
    /// <see cref="Accessing"/>), the bar (glyph 160h, 12 quads at +30h) and its fill
    /// (801caeec: POLY_F4 placed at (20h, 61h) .. (20h + work[44ch]+7b0h, 68h), yellow a0a000h while writing, green 00a000h
    /// and 100h wide once written, 801cb098).
    /// </summary>
    /// <summary>"accessing memory card..." linked on the frame drawn: 801d00bc..801d0110 link it when the frame counter
    /// work+2d8h mod 6 is 4 or 5, or once the bar is full ([33ch]+52h = 2); the counter steps with 801d01d0's calls
    /// (<paramref name="ticks"/>).</summary>
    public static bool Accessing(int ticks) => ticks % 6 >= 4;

    public static void Progress(MenuProgram program, bool written, Action<MenuPacket> add, int fill = 0x100, bool accessing = true)
    {
        if (accessing || written) program.Glyphs.Emit(add, 0x161, 0xa0, 0x64);
        program.Glyphs.Emit(add, 0x160, 0xa0, 0x64);
        if (written) fill = 0x100;
        add(MenuPacket.FlatQuad([(0x20, 0x61), (0x20 + fill, 0x61), (0x20, 0x68), (0x20 + fill, 0x68)], written ? 0x00a000 : 0x00a0a0, semi: false));
    }

    /// <summary>
    /// The icon's v for animation step <paramref name="step"/> (801e78c8's table at work[32ch] + file*5ch): frame 0 at
    /// 80h + card*10h, frame 1 at +20h, frame 2 at +40h; icon type 11h shows frame 0 at every step, 12h frames 0, 1, 0, 1,
    /// 0, 1 and 13h 0, 1, 2, 0, 1, 2.
    /// </summary>
    public static int IconV(int card, int type, int step)
    {
        int frames = type switch { 0x11 => 1, 0x12 => 2, 0x13 => 3, _ => throw new System.IO.InvalidDataException($"Card icon type {type:x2} is none of 11h..13h.") };
        return 0x80 + card * 0x10 + step % frames * 0x20;
    }

    /// <summary>
    /// 801cf5e4(first file, first block, end) for one card: each listed file's blocks (header +3) take the card's blocks in
    /// order, each drawn as the block object's POLY_FT4 (colour 80h, opaque, texture page 5) over the block's quad (the
    /// outline's corners through the same settled projection), texels (file*10h, v) to (+10h, v + 10h), CLUT
    /// GetClut(file*10h, 1c1h + card); linked by 801ce198 in block order.
    /// </summary>
    public static void Icons(MenuFileView view, int card, Action<MenuPacket> add, MenuProgram? program = null)
    {
        int block = card * BlocksPerCard;
        var files = view.Files[card];
        for (int i = 0; i < files.Length; i++)
        {
            int file = card * BlocksPerCard + i, u = file * 0x10 & 0xff, v = IconV(card, files[i][2], view.IconStep);
            for (int n = 0; n < files[i][3]; n++, block++)
            {
                var (x, y) = BlockOrigin(program ?? throw new ArgumentNullException(nameof(program)), block);
                add(MenuPacket.TexturedQuad([(x, y), (x + 16, y), (x, y + 16), (x + 16, y + 16)], [(u, v), (u + 16, v), (u, v + 16), (u + 16, v + 16)],
                    MenuPacket.Clut(file * 0x10, 0x1c1 + card), MenuPacket.Page(0, 0, 0x140, 0), 0x808080, semi: false, raw: false));
            }
        }
    }

    /// <summary>A block's place: 801e5924 builds block b's outline at (801e9894[b], 801e9914[b]), 16 x 16.</summary>
    public static (int X, int Y) BlockOrigin(MenuProgram program, int block) => (program.Half(0x801e9894 + (uint)block * 4), program.Half(0x801e9914 + (uint)block * 4));

    /// <summary>
    /// 801cfb48: for every block of a present card but its last (the card's 16th, b &amp; 15 = 15), its outline as two flat
    /// poly-lines (SetLineF3: top-left, top-right, bottom-right; then top-left, bottom-left, bottom-right) in green (0, ffh,
    /// 0), their corners 801e5924's model vertices (the block's place less (a0h, 70h)) through the frame's perspective
    /// (RotTransPers3 8004a67c; settled: no rotation, distance 200h = the projection's 200h, so each vertex is its place).
    /// </summary>
    /// <remarks>In the block choice (work+4d8h = 2) the chosen blocks' outlines are red (ffh, 0, 0), 801cfc74.</remarks>
    public static void BlockOutlines(MenuProgram program, ReadOnlySpan<bool> cards, Action<MenuPacket> add, FileSaveChoice? save = null)
    {
        for (int block = 0; block < Blocks; block++)
        {
            if (!cards[block / BlocksPerCard] || block % BlocksPerCard == BlocksPerCard - 1) continue;
            var (x, y) = BlockOrigin(program, block);
            int rgb = save != null && Chosen(save, block) ? 0x0000ff : 0x00ff00;
            add(MenuPacket.PolyLine([(x, y), (x + 16, y), (x + 16, y + 16)], rgb, semi: false));
            add(MenuPacket.PolyLine([(x, y), (x, y + 16), (x + 16, y + 16)], rgb, semi: false));
        }
    }

    /// <summary>801cf8d8: for each present card, its orb into the record (glyph 115h at (1eh + 90h*port, 36h); 122h for the
    /// card of the chosen block while the small cursors show, [33ch]+2fh) and its label glyph 162h + port at (1bh + 90h*port,
    /// 36h); the label's quads are linked first, then the orb.</summary>
    public static void CardLabels(MenuProgram program, ReadOnlySpan<bool> cards, Action<MenuPacket> add, int chosenCard = -1)
    {
        for (int port = 0; port < 2; port++)
        {
            if (!cards[port]) continue;
            program.Glyphs.Emit(add, 0x162 + port, 0x1b + 0x90 * port, 0x36);
            program.Glyphs.Emit(add, port == chosenCard ? 0x122 : 0x115, 0x1e + 0x90 * port, 0x36);
        }
    }
}
