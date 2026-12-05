// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Globalization;
using Xeno.Combat;
using Xeno.Disc;

namespace Xeno.Tests.Domain;

/// <summary>
/// --ability-gear=F.B:PARTY:ABILITY[.VARIANT] (drawn battle with the spec's party): the mounted slot 0's Gear asks for the ability
/// resource as its 73 does (800b8054, <see cref="Xeno.Battle.BattleGears.RequestAbility"/>), the battle frame loads and casts
/// it (800b8068) and the frames run until the cast's tasks end. Reports whether the ability's effect subs 46h / 47h / 51h
/// set up and freed the ability Gear in slot 0bh.
/// </summary>
internal static class AbilityGearContracts
{
    public static void Run(string spec, string image)
    {
        int split = spec.LastIndexOf(':');
        var asked = spec[(split + 1)..].Split('.');
        int ability = int.Parse(asked[0], CultureInfo.InvariantCulture), variant = asked.Length > 1 ? int.Parse(asked[1], CultureInfo.InvariantCulture) : 0;
        var parts = spec[..split].Split(':');
        using var disc = XenoDisc.OpenImage(image);
        var (world, _, playback, field, formation) = OpenPlayback(disc, parts);
        var gears = playback.Gears ?? throw new Exception("--ability-gear needs a mounted party slot 0.");
        string stop = ""; int frames = 0, seenFrames = 0; string? model = null; bool released = false;
        try
        {
            // As the action driver's start aims them (800bf3e8): the actor at the first enemy (slot 3), that enemy at the actor.
            var actor = playback.Bodies[0]!; var target = playback.Bodies[3] ?? throw new Exception("--ability-gear needs an enemy in slot 3.");
            playback.Vm.Actor = actor; playback.Vm.TargetMask = 1 << 3; playback.Vm.Targets.Clear(); playback.Vm.Targets.Add(target);
            actor.Target = target; target.Target = actor;
            playback.PreparedVariant = variant;   // 800c3df0: the ability's animation (a prepared word's bits 9..14)
            gears.RequestAbility(ability);
            for (; frames < 1200; frames++)
            {
                playback.Frame(); playback.UpdateCamera();   // as the drawn battle host steps them
                if (gears.Controllers[Xeno.Battle.BattleGears.AbilitySlot] != null) { seenFrames++; model ??= $"{gears.Rigs[Xeno.Battle.BattleGears.AbilitySlot]!.Resource - 0x100}"; }
                else if (seenFrames > 0) released = true;
                if (frames > 4 && playback.Vm.CountedTasks == 0 && playback.Vm.Tasks.Count <= 1 && (seenFrames == 0 || released)) break;
            }
        }
        catch (Xeno.Battle.BattleEffectException error) { stop = error.Message; }
        catch (Xeno.Battle.GearProgramException error) { stop = error.Message; }
        Console.WriteLine($"ABILITY_GEAR battle={field}.{formation} ability={ability} frames={frames} gear_model={model ?? "-"} slot_0b_frames={seenFrames} released={(released ? 1 : 0)} stop=\"{stop}\"");
        world.EndBattle();
    }

    internal static (XenoWorld World, BattleEncounter Encounter, Xeno.Battle.BattlePlayback Playback, int Field, int Formation) OpenPlayback(XenoDisc disc, string[] parts)
    {
        int field = int.Parse(parts[0].Split('.')[0], CultureInfo.InvariantCulture), formation = int.Parse(parts[0].Split('.')[1], CultureInfo.InvariantCulture);
        var world = DiscBattleContracts.Campaign(disc, parts, out _);
        var row = BattleArenaSource.Formation(FieldArchive.Load(disc, field).Encounters, formation);
        var arena = BattleArenaSource.Load(disc, row);
        var encounter = BattleEncounter.FromDisc(world, disc, field, formation);
        var playback = new Xeno.Battle.BattlePlayback(encounter, disc, new BattleFormation(row).EnemySet, arena.Configuration, world.NextRandom, Xeno.BattleEntryMode.Scripted);
        return (world, encounter, playback, field, formation);
    }
}
