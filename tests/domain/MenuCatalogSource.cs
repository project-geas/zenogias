// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xeno.Disc;

namespace Xeno.Tests.Domain;

/// <summary>The menu catalogues the menu contracts run against: decoded from the disc image given with --disc-image
/// (<see cref="DiscMenuCatalogs"/>, the runtime's own decoders), never from a fixture. --dump-menu-catalog=&lt;file&gt;
/// writes the main-menu catalogue (<see cref="MenuTables.MainMenu"/>) and Gear merchant 2's for the oracles that pick their inputs from it.</summary>
internal static class MenuCatalogSource
{
    public static string? Image;
    private static DiscMenuCatalogs? _catalogs;
    private static XenoDisc? _disc;
    public static DiscMenuCatalogs Catalogs
    {
        get
        {
            if (_catalogs != null) return _catalogs;
            _disc = XenoDisc.OpenImage(Image ?? throw new ArgumentException("The menu contracts need --disc-image=<disc1.bin>: the catalogues are decoded from the disc."));
            return _catalogs = DiscMenuCatalogs.For(_disc);
        }
    }
    public static MainMenuCatalog MainMenu => Catalogs.MainMenu;
    public static GearEquipmentCatalog GearEquipment => Catalogs.GearEquipment;
    /// <summary>Gear merchant <paramref name="merchant"/>'s catalogue from the disc (MenuTables.GearMerchant).</summary>
    public static GearMerchantCatalog GearMerchant(int merchant) { _ = Catalogs; return new(new MenuTables(_disc!).GearMerchant(merchant), Catalogs.GearEquipment); }
    public static void Dump(string path)
    {
        using var disc = XenoDisc.OpenImage(Image ?? throw new ArgumentException("--dump-menu-catalog needs --disc-image=<disc1.bin>."));
        var tables = new MenuTables(disc);
        File.WriteAllText(path, $"{{\"main_menu\":{tables.MainMenu().GetRawText()},\"gear_merchant_2\":{tables.GearMerchant(2).GetRawText()}}}");
        Console.WriteLine($"XENO_MENU_CATALOG_DUMPED {path}");
    }
}

internal static class ContractHelpers
{
    public static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    public static void Check(Wol.Engine.Combat.CommandResult result) { if (!result.Succeeded) throw new Exception(result.Error); }
    public static int[] Ints(JsonElement array) => array.EnumerateArray().Select(static value => value.GetInt32()).ToArray();
    public static int[] Ints(JsonElement row, string key) => Ints(row.GetProperty(key));
    public static Xeno.ItemStack[] Bank(JsonElement source)
    {
        var bank = new Xeno.ItemStack[source[0].GetArrayLength()];
        for (int slot = 0; slot < bank.Length; slot++) bank[slot] = new() { Item = source[0][slot].GetInt32(), Quantity = source[1][slot].GetInt32() };
        return bank;
    }
}
