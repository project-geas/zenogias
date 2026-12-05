// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno.Menu;

/// <summary>
/// What every main-menu entry does as it opens over the top level (Status 801e2be4, Equip, Items, Abilities, Gear): the
/// screen's pieces are built over a few frames while the top level stays, the screen matrix zooms in (801d1e80, then
/// <see cref="MenuScreenMatrix"/> once a frame), the party panels slide out (801d29a8(0, 0)), the gold window closes
/// (801d2cb4) and the entry's options unfold beside the dimmed arc (801e86c8).
/// </summary>
public static class MenuEntry
{
    /// <summary>
    /// 801d29a8(0, 0): the panels' paths reversed (801c81e0 from the settled origin back to the slide-in's start), speed 8;
    /// the loop builds the panels at their places (801d5a50), shows a frame (801c7bf4 at 801d2b48), steps every listed slot
    /// (801c8324) and stops once one has passed its end. Returns the frames it shows.
    /// </summary>
    public static int SlideOutFrames(MainMenuView view)
    {
        for (int calls = 1; calls < 1000; calls++)
            for (int slot = 0; slot < 3; slot++)
                if (view.Party[slot] != null && MenuMainScreen.Slide(Out(slot), 8, calls).Done) return calls;
        throw new InvalidOperationException("The party panels never finish sliding out.");
    }

    /// <summary>Slot <paramref name="slot"/>'s slide-out path (the slide-in's, reversed).</summary>
    public static (int X0, int Y0, int X1, int Y1) Out(int slot) { var (x0, y0, x1, y1) = MenuMainScreen.SlideOf(slot); return (x1, y1, x0, y0); }

    /// <summary>
    /// The top level's part of an entry's frame while it opens or closes: the panels <see cref="Calls"/> steps into their
    /// slide-out (<see cref="Out"/>) or slide-in (801d29a8(1, ..): the opening's paths, settled once done), and whether the
    /// gold (801ce464's money) and its window (slot 0) are linked.
    /// </summary>
    public readonly record struct Top(MainMenuView Main, int Calls, bool Leaving, bool Gold);

    /// <summary>The listed panels at their places (801d5a50).</summary>
    public static void Panels(MenuProgram program, Top top, Action<MenuPacket> add)
    {
        int slideIn = MenuMainScreen.SlideFrames(top.Main);
        for (int slot = 0; slot < 3; slot++)
            if (top.Main.Party[slot] is { } member)
                MenuMainScreen.PartySlotAt(program, slot, member, top.Leaving ? MenuMainScreen.Slide(Out(slot), 8, top.Calls).Place
                    : top.Calls >= slideIn ? MenuMainScreen.SlotOrigin(slot) : MenuMainScreen.Slide(MenuMainScreen.SlideOf(slot), 8, top.Calls).Place, add);
    }

    /// <summary>The top level's money with the panels (801ce464 links it after them).</summary>
    public static void Money(MenuProgram program, Top? top, Action<MenuPacket> add) { if (top is { Gold: true } shown) MenuMainScreen.Money(program, shown.Main.Gold, add); }

    /// <summary>The screen matrix <paramref name="frame"/> frames into an entry whose zoom starts (801d1e80) on frame
    /// <paramref name="zoomFrom"/>: one step a frame from the top level's matrix.
    /// <paramref name="start"/> is the matrix as the frame before the entry left it (work+1d8h / +1e0h are kept between entries:
    /// the launcher's far 800h (8001bef8) until a close, then the close's zoom out, stepped at the top level until it settles
    /// at e00h with its angle y turned, <see cref="AfterClose"/>); null: the launcher's.</summary>
    public static MenuScreenMatrix Matrix(int frame, int zoomFrom, MenuScreenMatrix? start = null) => Matrix(start ?? new MenuScreenMatrix(), frame, zoomFrom, zoomIn: true);

    /// <summary>The matrix <paramref name="frames"/> frames after a close started (801d1eb0 on its first frame; 801d1d40 steps
    /// it every frame of the closing and of the top level after it).</summary>
    public static MenuScreenMatrix AfterClose(int frames) => frames <= 0 ? MenuScreenMatrix.Near() : Closing(frames - 1);

    /// <summary>The screen matrix <paramref name="frame"/> frames after <paramref name="start"/>, its zoom in (801d1e80) or
    /// out (801d1eb0) started on frame <paramref name="zoomFrom"/>, one step (801d1d40) a frame.</summary>
    public static MenuScreenMatrix Matrix(MenuScreenMatrix start, int frame, int zoomFrom, bool zoomIn)
    {
        var matrix = start.Clone();
        for (int f = 0; f <= frame; f++) { if (f == zoomFrom) { if (zoomIn) matrix.ZoomIn(); else matrix.ZoomOut(); } matrix.Step(); }
        return matrix;
    }

    /// <summary>The frames 801d29a8(1, ..) shows as an entry closes: the slide-in's (<see cref="MenuMainScreen.SlideFrames"/>)
    /// and its last frame with the panels settled and the gold window (801d2bcc).</summary>
    public static int CloseFrames(MainMenuView main) => MenuMainScreen.SlideFrames(main) + 1;

    /// <summary>The top level's part of closing frame <paramref name="frame"/> (null once the slide-in is done).</summary>
    public static Top? Closing(MainMenuView main, int frame) { int slide = MenuMainScreen.SlideFrames(main); return frame <= slide ? new Top(main, frame, false, frame == slide) : null; }

    /// <summary>The matrix closing frame <paramref name="frame"/> projects with: 801d1eb0 from the loop's settled matrix.</summary>
    public static MenuScreenMatrix Closing(int frame) => Matrix(MenuScreenMatrix.Near(), frame, 0, zoomIn: false);

    /// <summary>
    /// The pieces of an entry built like Status's (801d2ec0's page): the strips (801d11f0) and the markers (801d14b0) from
    /// their first frames, the page (801ce660) a frame after the first, the stat block (801ceb5c) the next, the names / parts
    /// (801cebb4) with the zoom; each drawn through the screen matrix. <see cref="Settled"/> draws the loop's frame;
    /// <see cref="StripsClosing"/>: the strips stay linked while the entry closes (Status's; the Gear entry's are unlinked).
    /// </summary>
    public sealed record PagePieces(Action<Action<MenuPacket>> Strips, int StripsFrom, Action<Action<MenuPacket>> Page, Action<Action<MenuPacket>> Stats,
        Action<Action<MenuPacket>> Names, Action<Action<MenuPacket>> Markers, uint PlayTicks, int MainCursor, int Options, Action<Action<MenuPacket>> Shown,
        Action<MenuOrderTable> Settled, bool StripsClosing = true);

    /// <summary>The frames a page entry builds before its zoom starts (801d1e80) and the panels slide out.</summary>
    public const int PageBuild = 3;

    /// <summary>
    /// An entry built like Status (Status 801e2be4, Gear 801e23cc), frame by frame from its first frame: the top level still
    /// shown with the arc dimmed, the pieces built (<see cref="PageBuild"/> frames), then 801d1e80 and 801d29a8(0, 0): the
    /// panels' slide-out while the screen matrix zooms in; a frame without panels or the gold window (801d2cb4); the options'
    /// unfold 801e86c8(0) (<see cref="MenuArcs.OptionsUnfold"/>); then the loop. Returns false while the opening lasts.
    /// </summary>
    public static bool PageOpening(MenuProgram program, MainMenuView main, PagePieces pieces, int frame, MenuOrderTable table, MenuScreenMatrix? start = null)
    {
        int slide = SlideOutFrames(main), unfold = PageBuild + slide;
        if (frame > unfold + MenuArcs.OptionFrames(pieces.Options)) { pieces.Settled(table); return true; }
        PageFrame(program, pieces, Matrix(frame, PageBuild, start), frame, frame < unfold ? new Top(main, Math.Max(0, frame - PageBuild), true, true) : null,
            add => MenuArcs.OptionsUnfold(program, 0x801ea1ec + (uint)(pieces.MainCursor * 32), frame - unfold, add), table);
        return false;
    }

    /// <summary>
    /// A page entry closing (Cancel in its loop: 801d1eb0, then 801d29a8(1, ..)), frame by frame from its first frame: the
    /// screen's pieces and options through the screen matrix zooming out while the panels slide back in; the slide's last frame
    /// with the gold window; then the top level (true: <paramref name="top"/> draws it).
    /// </summary>
    public static bool PageClosing(MenuProgram program, MainMenuView main, PagePieces pieces, int frame, MenuOrderTable table, Action<MenuOrderTable> top)
    {
        if (Closing(main, frame) is not { } shown) { top(table); return true; }
        PageFrame(program, pieces, Closing(frame), int.MaxValue, shown, pieces.Shown, table, closing: true);
        return false;
    }

    private static void PageFrame(MenuProgram program, PagePieces pieces, MenuScreenMatrix matrix, int built, Top? top, Action<Action<MenuPacket>> options, MenuOrderTable table, bool closing = false)
    {
        var through = matrix.Through(table.AddElement);
        if (built >= pieces.StripsFrom && (!closing || pieces.StripsClosing)) pieces.Strips(through);
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        if (top is { } shown) Panels(program, shown, table.AddElement);
        if (built >= 1) pieces.Page(through);
        if (built >= 2) pieces.Stats(through);
        if (built >= PageBuild) pieces.Names(through);
        Money(program, top, table.AddElement);
        MenuMainScreen.PlayTime(program, pieces.PlayTicks, table.AddElement);
        pieces.Markers(through);
        MenuWindows.Link(program, table, top is { Gold: true } ? MenuMainScreen.Windows : [MenuMainScreen.Windows[1]]);
        MenuArcs.Dimmed(program, pieces.MainCursor, table.AddElement);
        options(table.AddElement);
        MenuMainScreen.Backdrop(table);
    }
}
