// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Combat;
using Xeno.Disc;

namespace Xeno.Tests.Domain;

/// <summary>
/// --turn-end-popup=F.B:PARTY (drawn battle with the spec's party; the party defends): party slot 0 carries poison (+7ch bit 800h) and the EP
/// regeneration (+80h bit 200h); each of its turn ends then has HP and EP results (8009ada0). The player defends (the battle
/// must last). At the first such turn end the popup 800be538 must hold the battle: the sprite in animation 0ah,
/// the slot's one hit number the last nonzero result's (each new number ends the sprite's previous one, 800bd3fc), the end poses (800bfe48)
/// waiting until the number has gone, then the sprite back in its earlier pose. With slot 0 mounted (e.g. 15.0:0m) the record
/// in 800ccb3c is the Gear's body record: it has no set (+48 = 0), so 800245d8 leaves its +af alone; the number is shown on
/// it all the same and the end poses wait for it.
/// </summary>
internal static class TurnEndPopupContracts
{
    public static void Run(string spec, string image)
    {
        var parts = spec.Split(':');
        using var disc = XenoDisc.OpenImage(image);
        var (world, encounter, playback, field, formation) = AbilityGearContracts.OpenPlayback(disc, parts);
        var state = encounter.State; var fei = state[0].Character;
        int pose = -1, posedFrames = 0, kind = -1, before = -1, after = -1, ticks = 0; bool numberGone = false;
        for (; ticks < 40000 && state.Cycle.Stage != TurnStage.Finished; ticks++)
        {
            fei.Status7c |= 0x800; fei.Status80 |= 0x200; fei.Hp = Math.Max(fei.Hp, fei.MaxHp / 2); fei.MaxEp = Math.Max(fei.MaxEp, 200);
            if (encounter.PlayerCanAct && ticks % 2 == 0)
            {
                encounter.Defend();
            }
            var stage = state.Cycle.Stage; int slot = state.Cycle.Slot;
            var result = encounter.AdvanceTick(); if (!result.Succeeded) throw new Exception(result.Error);
            if (stage != TurnStage.Poses && state.Cycle.Stage == TurnStage.Poses && slot == 0 && state.TurnEnd.ResultSlot == 0 && before < 0)
                before = (sbyte)playback.Bodies[0]!.U8(0xaf);
            playback.Frame(); playback.UpdateCamera();
            if (before >= 0 && after < 0)
            {
                var sprite = playback.Bodies[0]!; int now = (sbyte)sprite.U8(0xaf);
                if (now == 0xa) { posedFrames++; pose = now; }
                if ((state.Displays.ActiveMask & 1) != 0) kind = state.Displays[0].Kind;
                if ((state.Displays.ActiveMask & 1) == 0) numberGone = true;
                if (state.Cycle.Stage == TurnStage.Poses && state.TurnEnd.Completed != state.TurnEnd.Requested && (state.Displays.ActiveMask & 1) != 0 && state.TurnEnd.ResultSlot != 0 && kind >= 0)
                    throw new Exception("The end poses started while the turn-end number was still shown.");
                if (state.TurnEnd.ResultSlot == -1 && kind >= 0) { after = now; break; }
            }
        }
        // The number left is the last nonzero result's (HP 0, EP 1, fuel 0ah).
        XenogearsCombatRules.TurnEndResults(fei, out int hp, out int ep, out int fuel); int last = fuel != 0 ? 10 : ep != 0 ? 1 : hp != 0 ? 0 : -1;
        bool mounted = state[0].Mounted;
        if ((mounted ? posedFrames != 0 : pose != 0xa) || kind != last || !numberGone || after != before)
            throw new Exception($"Turn-end popup (mounted {mounted}): pose {pose:x} for {posedFrames} frames, number kind {kind}, number gone {numberGone}, pose before {before:x} after {after:x} (ticks {ticks}).");
        Console.WriteLine($"XENO_TURN_END_POPUP_PASS battle={field}.{formation} gear_body={(mounted ? 1 : 0)} pose_0a_frames={posedFrames} shown_kind={kind} (last of hp={hp} ep={ep} fuel={fuel}) restored_pose={after:x} ticks={ticks}");
        world.EndBattle();
    }
}
