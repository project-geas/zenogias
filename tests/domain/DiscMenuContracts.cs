// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Linq;
using Wol.Engine.Flow;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Tests.Domain;

/// <summary>
/// The disc path's menu owners: the typed catalogues read from the disc (<see cref="DiscMenuCatalogs"/>) feed the one
/// campaign (New Game from the same disc): the main menu opens over its party, a merchant sells to it and the Gear merchant,
/// name entry and party organisation take the disc tables; the field menu words (<see cref="FieldMenus"/>) serve one request
/// at a time. Argument: --disc-menus=&lt;disc1.bin&gt;.
/// </summary>
internal static class DiscMenuContracts
{
    public static void Run(string image)
    {
        using var disc = XenoDisc.OpenImage(image);
        var catalogs = DiscMenuCatalogs.For(disc);
        if (!ReferenceEquals(catalogs, DiscMenuCatalogs.For(disc))) throw new Exception("The disc catalogues were read twice.");
        var world = XenoNewGame.Create(disc);
        var field = new XenoFieldState(4, 0, catalogs);
        if (field.Shop == null || field.GearShop == null || field.NameEntry == null || !field.PartyOrganization.Installed) throw new Exception("A disc field lacks a menu owner.");

        var menu = new MainMenuState();
        if (!menu.Open(world, field.Menus.Mode & 0xff)) throw new Exception("The main menu did not open over the New Game party.");
        string leader = catalogs.MainMenu.Names[menu.Party[0]];
        menu.Close();

        // Merchant 1 (Lahan's): buy the first stock row once and confirm (Buy, right, accept, left = yes, accept).
        var shop = field.Shop; var receipt = new PresentationReceipt(-1, 0, 1);
        if (!shop.Request(world, receipt, 1)) throw new Exception("Merchant 1 did not open.");
        var stock = shop.Catalog.Stock[0]; uint gold = world.Gold; int owned = world.Inventory.Quantity(stock.Item);
        foreach (int button in new[] { 4, 0, 4, 2, 4 }) shop.Press(button, world.PartyFrameMask);
        if (world.Gold != gold - stock.Price || world.Inventory.Quantity(stock.Item) != owned + 1) throw new Exception($"The purchase of {stock.Item} at {stock.Price} did not reach the campaign (gold {gold}->{world.Gold}).");
        if (!shop.Cancel(receipt)) throw new Exception("The merchant did not close.");

        // 801cbbc8: the retail US program strips the Japanese blank 4fh, which the US font draws as "s"; Perfect Works Build
        // strips the US blank.
        char trailing = catalogs.MainMenu.Program == MenuProgramVariants.Retail ? 's' : ' ';
        if (!disc.IsJapanese && field.NameEntry.Trailing != trailing) throw new Exception($"The name entry strips '{field.NameEntry.Trailing}', not '{trailing}'.");
        if (!field.NameEntry.Installed(0) || field.NameEntry.Name(world, 0) != catalogs.MainMenu.Names[0]) throw new Exception("Name slot 0 is not the kernel's.");
        if (field.GearShop.Merchants.Length + catalogs.GearMerchantErrors.Count(e => e != null) != MenuTables.GearMerchants) throw new Exception("The Gear merchants are incomplete.");

        // The field menu words: a script request is served once; the button is refused while one is pending.
        var words = new FieldMenus();
        words.Raise(FieldMenus.Shop); words.Parameter = 1;
        if (words.Button(0x10, false, true)) throw new Exception("The menu button was taken over a pending request.");
        if (words.Dispatchable(1, 0) || words.Dispatchable(0, 0x800) || !words.Dispatchable(0, 0)) throw new Exception("800789b8's frame and body gates are wrong.");
        words.Served();
        if (words.Request != FieldMenus.None || words.Pending != 0) throw new Exception("Serving did not clear 800adb64 / 8004f350.");
        words.Mode = 0x101;
        if (!words.Button(0x10, false, true) || words.Request != FieldMenus.MainMenu || words.Parameter != 1 || words.Serves(true)) throw new Exception("The menu button's request is wrong.");
        Console.WriteLine($"XENO_DISC_MENUS_PASS leader={leader} merchants={catalogs.Merchants.Length} stock={catalogs.Merchants.Sum(m => m.Stock.Length)} bought={stock.Item}@{stock.Price} gold={gold}->{world.Gold} gear_merchants={catalogs.GearMerchants.Length} refused=[{string.Join("; ", catalogs.GearMerchantErrors.Where(e => e != null))}] names={field.NameEntry.Targets.Length}");
    }
}
