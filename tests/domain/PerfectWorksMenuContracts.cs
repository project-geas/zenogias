// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Disc;

namespace Xeno.Tests.Domain;

/// <summary>The menu rules for the Perfect Works Build routines (<see cref="MenuProgramVariants"/>) beside retail's.</summary>
internal static class PerfectWorksMenuContracts
{
    private static void Require(bool condition, string message) => ContractHelpers.Require(condition, message);

    public static void Run()
    {
        var patched = new MenuProgramVariants { DriveCaps = true, StatusAgilityTwenty = true };
        // A Drive with every stat bit: retail adds the four bytes and both maxima and caps them afterwards; the patched
        // 801e3304 caps each as it adds and also adds agility (200h) and the learning rate (100h).
        var drive = new FieldItem("", "", 0, false, 10, 4, 0xff00);
        CharacterState Member() => new(0) { Attack = 195, Defence = 10, Ether = 10, EtherDefence = 10, MaxHp = 995, MaxEp = 95, Agility = 15, LearningRate = 10, Hp = 1, Ep = 1 };
        var retail = Member(); FieldItemRules.Apply(retail, drive);
        Require(retail.Attack == 200 && retail.MaxHp == 999 && retail.MaxEp == 99 && retail.Agility == 15 && retail.LearningRate == 10, "The retail Drive differs from 801e3304.");
        var rebalanced = Member(); FieldItemRules.Apply(rebalanced, drive, patched);
        Require(rebalanced.Attack == 200 && rebalanced.Defence == 20 && rebalanced.MaxHp == 999 && rebalanced.MaxEp == 99 && rebalanced.Agility == 16 && rebalanced.LearningRate == 12,
            "The patched Drive differs from the rebalanced 801e3304.");
        var quick = new CharacterState(0) { Agility = 30 };
        Require(CharacterEquipmentCatalog.Display(quick).Agility == 16 && CharacterEquipmentCatalog.Display(quick, patched).Agility == 20, "The Status agility cap differs from 801e3c18.");
        Console.WriteLine("XENO_PW_MENU_PASS checks=3");
    }
}
