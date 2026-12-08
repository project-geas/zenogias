// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Xeno.Disc;

namespace Xeno;

/// <summary>
/// The menu, shop and name-entry catalogues: the typed owners' immutable tables read from the disc once per disc
/// (<see cref="MenuTables"/>, one decoder per table) and shared by every field.
/// </summary>
public sealed class DiscMenuCatalogs
{
    private static readonly ConditionalWeakTable<XenoDisc, DiscMenuCatalogs> Cache = new();
    public MainMenuCatalog MainMenu { get; }
    public ShopCatalog[] Merchants { get; }
    public GearEquipmentCatalog GearEquipment { get; }
    public GearMerchantCatalog[] GearMerchants { get; }
    /// <summary>Gear merchants whose stock the typed owner refuses (merchant 15 lists weapon 101 of a 100-row table), with the
    /// reason; a script that opens one stops with it. Merchant 15 is opened by no literal: only fe 5a with variable 16h, in
    /// the developer's leftover debug actor (field 488 actor 56, field 723 actor 20, entry 1: 37 sets 16h to 0, its choice
    /// steps it by +1 / -1 with 3c / 3d, so 15 is a value it can hold). That actor runs every frame (object flags 1e0h) and
    /// opens its menu while variable 50h is 0 (New Game's value; only the debug actors and the debug fields 0, 721 and 728 write it)
    /// and the held pad word is exactly 2. In field 488, the only story field with it, the menu's first window (d2 0d)
    /// shows message 13 of a 13-message block: its text lies outside the block (retail prints the heap; the one text
    /// decoder throws), before any choice. Field 723 is entered only from the debug fields 0, 728 and the debug actors
    /// (98 / 47 with literal 723). So no defined retail play opens merchant 15 (tests/fieldvm variable-sites,
    /// menu-sites; menudraw5 handoff).</summary>
    public string?[] GearMerchantErrors { get; } = new string?[MenuTables.GearMerchants];
    /// <summary>The name-entry program's targets: every named slot of the kernel's 31 (fe 58 may name any of them).</summary>
    public JsonElement NameEntry { get; }
    /// <summary>The kernel's eleven character names (party organisation).</summary>
    public string[] CharacterNames { get; }
    /// <summary>fe da's two questions (menu request 6, module 11): 801cacf8 -> 801d2f4c draws menu text rows 0x7d..0x7f
    /// ("Do you want to save?" and the answers) and, after a left answer or cancel, 0x80..0x82.</summary>
    public SavePromptPlan SavePrompt { get; }
    /// <summary>801c8730: three menu-text rows per required disc, starting at 0x83 (Disc 1) and 0x86 (Disc 2).</summary>
    public string[] InsertDisc { get; }

    private DiscMenuCatalogs(XenoDisc disc)
    {
        var tables = new MenuTables(disc);
        MainMenu = new(tables.MainMenu(), MenuProgramVariants.Read(disc));
        Merchants = Enumerable.Range(0, MenuTables.Merchants).Select(m => new ShopCatalog(tables.Merchant(m))).ToArray();
        // One Gear parts table: the menu's Gear entry and the Gear merchants share it.
        GearEquipment = (MainMenu.Gear ?? throw new InvalidOperationException("The disc's main-menu catalogue has no Gear tables.")).Equipment;
        GearMerchants = Enumerable.Range(0, MenuTables.GearMerchants).Select(m =>
        {
            try { return new GearMerchantCatalog(tables.GearMerchant(m), GearEquipment); }
            catch (ArgumentException error) { GearMerchantErrors[m] = $"Gear merchant {m}: {error.Message} ({tables.GearMerchant(m).GetRawText()})"; return null; }
        }).OfType<GearMerchantCatalog>().ToArray();
        var names = tables.Names;
        NameEntry = tables.NameEntry(Enumerable.Range(0, names.Length).Where(slot => names[slot].Length != 0));
        CharacterNames = names[..11];
        var menuText = tables.MenuText();
        InsertDisc = Enumerable.Range(0, XenoDiscSet.DiscCount).Select(index => string.Join("\n", menuText.Skip(0x83 + index * 3).Take(3).Select(line => line.Trim()).Where(line => line.Length != 0))).ToArray();
        char[] answerSeparators = disc.IsJapanese ? [' ', XenoText.Character(0x4f)[0]] : [' '];
        SavePromptQuestion Question(int first)
        {
            if (first + 2 >= menuText.Length) throw new InvalidOperationException($"Save prompt text {first:x} lies outside the menu text.");
            var lines = new[] { menuText[first].Trim(), menuText[first + 1].Trim() }.Where(line => line.Length > 0).ToArray();
            var answers = menuText[first + 2].Split(answerSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0 || answers.Length != 2) throw new InvalidOperationException($"Save prompt text {first:x} is not two rows and two answers.");
            return new(lines, answers[0], answers[1]);
        }
        SavePrompt = new(Question(0x7d), Question(0x80));
    }

    public static DiscMenuCatalogs For(XenoDisc disc) => Cache.GetValue(disc, static d => new DiscMenuCatalogs(d));
}
