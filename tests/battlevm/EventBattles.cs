// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using Xeno.Battle;
using Xeno.Disc;

namespace Xeno.Tests.BattleVm;

/// <summary>
/// The field formations of a disc that run a battle event (formation flag 0x20, event byte 3): per formation the
/// escort flag, mounted enemies, and the host routines the opening call (800712e4) reaches before its OP22, with a
/// host that finishes every engine wait after a few frames. Chooses the battles a rendered disc-path run can show.
/// </summary>
internal static class EventBattles
{
    internal sealed class Recorder : BattleEventHostBase
    {
        public BattleEventInterpreter? Interpreter;
        public readonly SortedDictionary<string, int> Calls = new(StringComparer.Ordinal);
        public int TotalCalls, Frame;
        private readonly List<(int Due, Action Done)> _pending = new();
        protected override void Note(string name) { TotalCalls++; Calls[name] = Calls.GetValueOrDefault(name) + 1; }
        private void Later(Action done) => _pending.Add((Frame + 3, done));
        public void Advance() { Frame++; foreach (var (_, done) in _pending.Where(p => p.Due <= Frame).ToList()) done(); _pending.RemoveAll(p => p.Due <= Frame); }
        public override void GearAction(int gear, int targetMask, int action) { Note("GearAction"); Later(() => Interpreter!.GearActionFinished(gear)); }
        public override void SpriteTravel(int participant, int x, int y, int z, bool turn) { Note("SpriteTravel"); Later(() => Interpreter!.SpriteFinished(participant)); }
        public override void SpriteAttack(int attacker, int target, int animation) { Note("SpriteAttack"); Later(() => Interpreter!.SpriteFinished(attacker)); }
    }

    public static int Run(string image, int budget)
    {
        using var disc = XenoDisc.OpenImage(image);
        var bank = ResourceContainer.Split(disc.DirectoryFile(32, 0));
        int fields = FieldArchive.FieldCount(disc), found = 0;
        for (int field = 0; field < fields; field++)
        {
            if (FieldArchive.Classify(disc.Field(field)) != FieldArchive.SlotKind.Archive) continue;
            byte[] encounters;
            try { encounters = FieldArchive.Load(disc, field).Encounters; } catch (Exception) { continue; }
            if (encounters.Length < 0x210) continue;
            for (int row = 0; row < 16; row++)
            {
                var formation = new BattleFormation(BattleArenaSource.Formation(encounters, row));
                if (!formation.EventEnabled || formation.Event * 2 >= bank.Length || bank[formation.Event * 2].Length == 0) continue;
                found++;
                var program = new BattleEventProgram(XenoDisc.Unpack(bank[formation.Event * 2]));
                var (world, battle, state) = EventDryRun.BeginSampleBattle();
                var host = new Recorder();
                var ev = new BattleEventInterpreter(program, state, host, position => position) { Battle = battle };
                host.Interpreter = ev;
                string outcome;
                try
                {
                    ev.BeginCall(); int frame = 0;
                    for (; frame < budget; frame++) { host.Advance(); if (!ev.Frame()) break; }
                    outcome = frame < budget ? $"returned frames={frame + 1}" : "running";
                }
                catch (Exception error) { outcome = "stop: " + error.Message; }
                world.EndBattle();
                int mounted = Enumerable.Range(0, 8).Count(index => formation.HasEnemy(index) && formation.EnemyMounted(index));
                Console.WriteLine($"EVENT_BATTLE {field}.{row} event={formation.Event} flags={formation.Flags:x2} escort={((formation.Flags & 0x10) != 0 ? 1 : 0)} enemies={Enumerable.Range(0, 8).Count(formation.HasEnemy)} mounted_enemies={mounted} actors={program.ActorCount} halted={(state.Halted ? 1 : 0)} ended={(state.EndRequested ? 1 : 0)} scripted_defeat={(state.ScriptedDefeat ? 1 : 0)} {outcome} calls={string.Join(',', host.Calls.Select(p => $"{p.Key}:{p.Value}"))}");
            }
        }
        Console.WriteLine($"EVENT_BATTLES disc={disc.DiscNumber} formations={found}");
        return 0;
    }
}
