// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Disc;

namespace Xeno.Menu;

/// <summary>
/// The merchant's questions (801cba50(message, ffh, 1) -> 801cb384, as the main menu's 801cacf8 -> 801d2f4c): Buy's
/// "Total ... G. / Is that okay?" (8fh, after 801cf678 built the total), "Cancel all purchases?" (8ch), Sell's total
/// question (95h) and "Cancel all sales?" (92h). Linked by 801cb014 as 801cabf4 links them: the small cursor (801c9c2c:
/// 801cb224's glyph 108h at half scale at (801d1ff8[i], 801d2008[i]), Yes 2, No 3), the three message lines (801ca404),
/// the cursor's draw mode (801c8e28), the total (801ccff4 while [work+33ch]+5bh: +1220h), the dimmed arc (801ca444), the
/// window (slot 4: 801c896c(4, 42h, 46h, bch, 40h, 0, 1, 4, 0)) and the backdrop.
/// </summary>
public static class MenuShopQuestionScreen
{
    public const int BuyTotal = 0x8f, BuyCancel = 0x8c, SellTotal = 0x95, SellCancel = 0x92, ChooseMember = 0x98;
    public const uint CursorX = 0x801d1ff8, CursorY = 0x801d2008;
    public static readonly MenuWindow Window = new(4, 0x42, 0x46, 0xbc, 0x40, ScreenMatrix: true);

    /// <summary>The question of a merchant page (<see cref="ShopPage.BuyConfirm"/> and the others), null on any other page.</summary>
    public static int? Message(ShopPage page) => page switch
    {
        ShopPage.BuyConfirm => BuyTotal, ShopPage.BuyCancel => BuyCancel, ShopPage.SellConfirm => SellTotal, ShopPage.SellCancel => SellCancel, _ => null,
    };

    /// <summary>
    /// <paramref name="message"/>'s window with the cursor on Yes or No over the arc dimmed at the first screen's entry
    /// <paramref name="selection"/>; <paramref name="total"/> (the total questions):
    /// 801cf678's figure, the nine digits of 801c50e8 without the blank ones, glyph = digit at (6bh + 8*digit, 54h).
    /// </summary>
    public static void Draw(MenuProgram program, XenoFont font, int message, bool yes, uint? total, int selection, MenuOrderTable table)
    {
        table.AddElement(MenuFileScreen.SmallCursor(program, yes ? 2 : 3, CursorX, CursorY));
        // 801cb384: lines message + 0..2 placed at (50h, 50h + 10h*line) by 801c6e90, sampled as 801d2f4c's.
        MenuFileScreen.MessageLines(program, font, message, table.AddElement, 0x50, 0x50);
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        if (total is uint figure) MenuCharacterPage.Figure(program, figure, 0, MainMenuPanel.NumberDigits, 0x6b, 0x54, true, table.AddElement);
        MenuMainScreen.Arc(program, selection, packet => table.AddElement(MenuArcs.Faded(packet, 0x20)), 3, MenuShopScreen.ArcTable);
        MenuWindows.Link(program, table, [Window]);
        MenuMainScreen.Backdrop(table);
    }

    /// <summary>
    /// Sell's Equipment category: "Choose party member." (98h) in the question's window over the characters of work+30ch,
    /// 801ccff4 linking the frame pair (801c6b90, red LINE_F3s) of the member under the cursor (<paramref name="cursor"/>,
    /// 469ch + i) and the portraits (801cd5d0), then the first screen's arc dimmed on Sell, the window and the backdrop.
    /// </summary>
    public static void Equipped(MenuProgram program, XenoFont font, int[] shown, int cursor, MenuOrderTable table)
    {
        MenuFileScreen.MessageLines(program, font, ChooseMember, table.AddElement, 0x50, 0x50);
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        var wearers = new MenuShopWearer[shown.Length];
        for (int i = 0; i < shown.Length; i++) wearers[i] = new(shown[i], i == cursor, false, 0, false, 0, false);
        MenuShopBuyScreen.Frames(program, wearers, table.AddElement);
        MenuShopBuyScreen.Portraits(program, wearers, table.AddElement);
        MenuMainScreen.Arc(program, MenuShopScreen.Sell, packet => table.AddElement(MenuArcs.Faded(packet, 0x20)), 3, MenuShopScreen.ArcTable);
        MenuWindows.Link(program, table, [Window]);
        MenuMainScreen.Backdrop(table);
    }
}
