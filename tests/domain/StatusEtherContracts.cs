// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Text.Json;
using Wol.Engine.Combat;
using Xeno.Combat;
using Xeno.Disc;

namespace Xeno.Tests.Domain;

/// <summary>Isolated method cases against original 80094310/80095a78, never campaign saves.</summary>
internal static class StatusEtherContracts
{
    public static void Run(string path)
    {
        using var cases=JsonDocument.Parse(File.ReadAllBytes(path));int count=0;
        foreach(var c in cases.RootElement.EnumerateArray())
        {
            byte[] raw=Convert.FromHexString(c.GetProperty("raw").GetString()!);
            var decoded=BattleAttackRecord.Decode(raw,false,out var reason)??throw new Exception(reason);
            using var stream=new MemoryStream();using(var writer=new Utf8JsonWriter(stream)){writer.WriteStartArray();decoded.Write(writer);writer.WriteEndArray();}
            using var records=JsonDocument.Parse(stream.ToArray());
            var world=new XenoWorld{RandomSeed=c.GetProperty("seed").GetUInt32()};
            world.Roster.AddInactive(new CharacterState(0){Hp=100,MaxHp=100,CommandLoadout=c.GetProperty("loadout").GetInt32(),Ether=0});
            world.Roster.SetActive(new[]{0});foreach(var actor in world.Roster.Active)actor.Available=true;
            var b=world.BeginBattle();b[0].SetBody(false);
            foreach(int slot in new[]{3,4}){b[slot].SetEnemy(new CharacterState(slot){Hp=100,MaxHp=100});b[slot].SetBody(false);}
            var targets=new[]{b[3],b[4]};var profile=AttackProfile.Import(records.RootElement,b[0],targets);
            var executor=new CommandExecutor<XenoWorld,CombatCommand>(new XenogearsCombatRules());
            b.Queue.Requested=1;b.Queue.ExpectedProgram=BattleProgram.PlayerTechnique;
            b.PlayerPlan.Add(new(BattleActionKind.Attack,TargetMask:c.GetProperty("targets").GetInt32()));
            Check(executor.ExecuteImmediate(world,new CombatCommand(CombatOperation.BeginSequence,b[0])));
            Check(executor.ExecuteImmediate(world,new CombatCommand(CombatOperation.CalculatePlan,b[0],Targets:targets,Profiles:new[]{profile})));
            if(world.RandomSeed!=c.GetProperty("finalseed").GetUInt32() || b.ConditionMessage!=c.GetProperty("message").GetInt32())throw new Exception($"Ether status RNG/message mismatch case {count}.");
            foreach(var r in c.GetProperty("recipients").EnumerateArray())
            {
                int slot=r.GetProperty("slot").GetInt32();var actor=b[slot].Character;
                int[] status={actor.Status7c,actor.Status80,actor.Status84,actor.Status88,actor.Status8c};
                for(int i=0;i<status.Length;i++)if(status[i]!=r.GetProperty("status")[i].GetInt32())throw new Exception($"Ether status word mismatch case {count}, slot{slot} word{i}.");
                for(int i=0;i<13;i++)if(actor.StatusTimers[i]!=r.GetProperty("timers")[i].GetInt32())throw new Exception($"Ether status timer mismatch case {count} slot{slot} timer{i}.");
                int kind=b.Queue.Playback.Preparation[0].Impact[slot].Type;
                if((kind&255)!=r.GetProperty("type").GetInt32())throw new Exception($"Ether status packet mismatch case {count}.");
            }
            uint seed=world.RandomSeed;
            Check(executor.ExecuteImmediate(world,new CombatCommand(CombatOperation.CalculatePlan,b[0],Targets:targets,Profiles:new[]{profile})));
            if(world.RandomSeed!=seed)throw new Exception("Completed Ether status recalculated its cast roll.");
            count++;
        }
        Console.WriteLine($"XENO_STATUS_ETHER_NATIVE_PASS cases={count}");
    }
    private static void Check(CommandResult result) => ContractHelpers.Check(result);
}
