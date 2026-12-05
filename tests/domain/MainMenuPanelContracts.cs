// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Xeno.Tests.Domain;

/// <summary>The native panel figures against the original routines (tests/validate_menu_panel.py).</summary>
internal static class MainMenuPanelContracts
{
    private static void Require(bool condition,string message) => ContractHelpers.Require(condition,message);
    public static void Run(string file)
    {
        using var fixture=JsonDocument.Parse(File.ReadAllText(file));var root=fixture.RootElement;int times=0,numbers=0,panels=0;
        Span<int> digits=stackalloc int[MainMenuPanel.NumberDigits];
        foreach(var test in root.GetProperty("times").EnumerateArray())
        {
            uint ticks=test.GetProperty("ticks").GetUInt32();MainMenuPanel.TimeOfPlay(ticks,digits);
            Require(digits[..MainMenuPanel.TimeDigits].SequenceEqual(test.GetProperty("digits").EnumerateArray().Select(static value=>value.GetInt32()).ToArray()),$"The play-time digits of {ticks} differ from 801c7f34.");
            times++;
        }
        foreach(var test in root.GetProperty("numbers").EnumerateArray())
        {
            uint value=test.GetProperty("value").GetUInt32();MainMenuPanel.Number(value,digits);
            Require(digits.SequenceEqual(test.GetProperty("digits").EnumerateArray().Select(static value=>value.GetInt32()).ToArray()),$"The digits of {value} differ from 801c80b8: {string.Join(",",digits.ToArray())} for {test.GetProperty("digits")}");
            numbers++;
        }
        foreach(var test in root.GetProperty("panels").EnumerateArray())
        {
            var member=new CharacterState(test.GetProperty("character").GetInt32()) {PhysicalExpRemaining=test.GetProperty("physical").GetInt32(),EtherExpRemaining=test.GetProperty("ether").GetInt32()};
            var (physical,ether)=MainMenuPanel.ExperienceToNext(member);var drawn=test.GetProperty("drawn");
            Require(physical.Length==drawn[0].GetInt32() && ether.Length==drawn[1].GetInt32(),$"The party panel draws {drawn} digits for '{physical}' and '{ether}'.");
            panels++;
        }
        var abilities=MenuCatalogSource.MainMenu.Abilities!;int row=0;
        foreach(var drawn in root.GetProperty("buttons").EnumerateArray())
        {
            string expected=string.Concat(drawn.EnumerateArray().Select(static glyph=>glyph.GetInt32() switch { 0xf9=>"\u2715",0xfa=>"\u25b3",_=>"\u25a1" }));
            Require(AbilityRules.Buttons(abilities,row)==expected,$"Deathblow row {row} draws {expected}, not {AbilityRules.Buttons(abilities,row)}.");row++;
        }
        Console.WriteLine($"XENO_NATIVE_MENU_PANEL_PASS play_time={times} numbers={numbers} panels={panels} deathblow_rows={row}");
    }
}
