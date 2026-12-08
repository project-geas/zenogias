// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Xeno.Battling;

namespace Xeno.Tests.Domain;

/// <summary>Replays owned-retail cases of the Battling computer opponent (tests/validate_battling_opponent.py)
/// through BattlingOpponent: the step 80090e10, the block init 80090cc0 and the practice step 8008f280. Every
/// modelled field of both records, both blocks and the globals (generator seed included) must equal retail, and
/// the calls must not allocate.</summary>
public static class BattlingOpponentContracts
{
    sealed record Field(string Name, Func<BattlingFighter,long> Get, Action<BattlingFighter,long> Set);
    sealed record BlockField(string Name, Func<BattlingOpponentState,long> Get, Action<BattlingOpponentState,long> Set);
    sealed record Global(string Name, Func<BattlingMatchState,BattlingComputer,long> Get, Action<BattlingMatchState,BattlingComputer,long> Set);

    static List<Field> Fields()
    {
        var fields=new List<Field>
        {
            new("position_x",f=>f.Position.X,(f,v)=>f.Position.X=(int)v),
            new("position_y",f=>f.Position.Y,(f,v)=>f.Position.Y=(int)v),
            new("position_z",f=>f.Position.Z,(f,v)=>f.Position.Z=(int)v),
            new("position_w",f=>f.PositionW,(f,v)=>f.PositionW=(int)v),
            new("stick_magnitude",f=>f.StickMagnitude,(f,v)=>f.StickMagnitude=(int)v),
            new("move_direction",f=>f.MoveDirection,(f,v)=>f.MoveDirection=(int)v),
            new("ramp_rise",f=>f.RampRise,(f,v)=>f.RampRise=(int)v),
            new("ramp_fall",f=>f.RampFall,(f,v)=>f.RampFall=(int)v),
            new("hp",f=>f.Hp,(f,v)=>f.Hp=(short)v),
            new("heat",f=>f.Heat,(f,v)=>f.Heat=(short)v),
            new("max_hp",f=>f.MaxHp,(f,v)=>f.MaxHp=(short)v),
            new("shot_heat",f=>f.ShotHeat,(f,v)=>f.ShotHeat=(short)v),
            new("locomotion",f=>f.Locomotion,(f,v)=>f.Locomotion=(byte)v),
            new("action",f=>f.Action,(f,v)=>f.Action=(byte)v),
            new("control_angle_base",f=>f.ControlAngleBase,(f,v)=>f.ControlAngleBase=(short)v),
            new("control_angle",f=>f.ControlAngle,(f,v)=>f.ControlAngle=(short)v),
            new("flags",f=>(uint)f.Flags,(f,v)=>f.Flags=(BattlingFighterFlags)(uint)v),
            new("nearest_shot_distance",f=>f.NearestShotDistance,(f,v)=>f.NearestShotDistance=(int)v),
            new("nearest_shot",f=>f.NearestShot,(f,v)=>f.NearestShot=(sbyte)v),
            new("hits_taken",f=>f.HitsTaken,(f,v)=>f.HitsTaken=(short)v),
        };
        for (int slot=0;slot<BattlingFighter.QueueLength;slot++) { int at=slot; fields.Add(new("queue_"+at,f=>f.Queue[at],(f,v)=>f.Queue[at]=(byte)v)); }
        fields.Add(new("queue_write",f=>f.QueueWrite,(f,v)=>f.QueueWrite=(byte)v));
        fields.Add(new("queue_read",f=>f.QueueRead,(f,v)=>f.QueueRead=(byte)v));
        fields.Add(new("queue_count",f=>f.QueueCount,(f,v)=>f.QueueCount=(byte)v));
        fields.Add(new("combo_state",f=>f.ComboState,(f,v)=>f.ComboState=(byte)v));
        for (int slot=0;slot<BattlingFighter.ProjectileCount;slot++) { int at=slot; fields.Add(new("shot_mode_"+at,f=>f.Projectiles[at].Mode,(f,v)=>f.Projectiles[at].Mode=(byte)v)); }
        return fields;
    }

    static List<BlockField> BlockFields(BattlingFighter[] pair)=>new()
    {
        new("fighter",s=>Array.IndexOf(pair,s.Fighter),(s,v)=>s.Fighter=pair[v]),
        new("timer",s=>s.Timer,(s,v)=>s.Timer=(short)v),
        new("init_sixteen",s=>s.InitSixteen,(s,v)=>s.InitSixteen=(byte)v),
        new("init_ten",s=>s.InitTen,(s,v)=>s.InitTen=(byte)v),
        new("state",s=>s.State,(s,v)=>s.State=(byte)v),
        new("count",s=>s.Count,(s,v)=>s.Count=(byte)v),
        new("angle",s=>s.Angle,(s,v)=>s.Angle=(short)v),
        new("magnitude",s=>s.Magnitude,(s,v)=>s.Magnitude=(short)v),
        new("hold",s=>s.Hold,(s,v)=>s.Hold=(byte)v),
        new("level",s=>s.Level,(s,v)=>s.Level=(byte)v),
        new("weight_a",s=>s.WeightA,(s,v)=>s.WeightA=(int)v),
        new("weight_b",s=>s.WeightB,(s,v)=>s.WeightB=(int)v),
        new("weight_c",s=>s.WeightC,(s,v)=>s.WeightC=(int)v),
        new("weight_d",s=>s.WeightD,(s,v)=>s.WeightD=(int)v),
        new("phase",s=>s.Phase,(s,v)=>s.Phase=(int)v),
        new("gauge_limit",s=>s.GaugeLimit,(s,v)=>s.GaugeLimit=(int)v),
        new("far_distance",s=>s.FarDistance,(s,v)=>s.FarDistance=(int)v),
        new("flags",s=>s.Flags,(s,v)=>s.Flags=(uint)v),
        new("hit_snap",s=>s.HitSnap,(s,v)=>s.HitSnap=(short)v),
    };

    static List<Global> Globals()=>new()
    {
        new("distance_xz",(m,c)=>m.DistanceXZ,(m,c,v)=>m.DistanceXZ=(int)v),
        new("distance",(m,c)=>m.Distance,(m,c,v)=>m.Distance=(int)v),
        new("bearing",(m,c)=>m.Bearing,(m,c,v)=>m.Bearing=(int)v),
        new("hp_floor",(m,c)=>m.HpFloor,(m,c,v)=>m.HpFloor=(byte)v),
        new("tether",(m,c)=>m.Tether,(m,c,v)=>m.Tether=(byte)v),
        new("seed",(m,c)=>m.Random.Seed,(m,c,v)=>m.Random.Seed=(uint)v),
        new("level",(m,c)=>c.Level,(m,c,v)=>c.Level=(byte)v),
        new("practice_behaviour",(m,c)=>c.PracticeBehaviour,(m,c,v)=>c.PracticeBehaviour=(byte)v),
        new("shown_behaviour",(m,c)=>c.ShownBehaviour,(m,c,v)=>c.ShownBehaviour=(byte)v),
        new("second_computer",(m,c)=>c.SecondComputer,(m,c,v)=>c.SecondComputer=(byte)v),
    };

    static byte[] Bytes(JsonElement list)
    {
        var bytes=new byte[list.GetArrayLength()]; int index=0;
        foreach (var value in list.EnumerateArray()) bytes[index++]=value.GetByte();
        return bytes;
    }

    static BattlingGearRules Gear(JsonElement values)
    {
        // class bits, three weights, 15 damage bytes, 15 combo class bytes.
        var gear=new BattlingGearRules { ClassBits=values[0].GetByte() };
        for (int index=0;index<3;index++) gear.ComputerWeights[index]=values[1+index].GetByte();
        for (int state=0;state<BattlingGearRules.ComboStates;state++)
        {
            gear.MoveDamage[state]=values[4+state].GetByte();
            gear.Combos[state].Class=values[19+state].GetByte();
        }
        return gear;
    }

    static void Schema(JsonElement names, IReadOnlyList<string> expected, string what) => BattlingFighterContracts.Schema(names, expected, what);

    static void Check(string what, long actual, long expected, Func<string> describe)
    {
        if (actual!=expected) throw new Exception($"{what} differs from retail in {describe()}: {actual} != {expected}.");
    }

    static void Expect(long[] expected, JsonElement before, JsonElement changed)
    {
        for (int index=0;index<expected.Length;index++) expected[index]=before[index].GetInt64();
        for (int index=0;index<changed.GetArrayLength();index+=2) expected[changed[index].GetInt32()]=changed[index+1].GetInt64();
    }

    public static void Run(string file)
    {
        using var fixture=JsonDocument.Parse(File.ReadAllText(file));
        var root=fixture.RootElement;
        var fields=Fields(); var globals=Globals();
        var placeholder=new BattlingFighter[2]; var blockFields=BlockFields(placeholder);
        var schema=root.GetProperty("schema");
        Schema(schema.GetProperty("fighter"),fields.ConvertAll(static field=>field.Name),"fighter");
        Schema(schema.GetProperty("block"),blockFields.ConvertAll(static field=>field.Name),"block");
        Schema(schema.GetProperty("globals"),globals.ConvertAll(static global=>global.Name),"global");
        if (schema.GetProperty("gear").GetArrayLength()!=34) throw new Exception("The exported Gear schema changed.");

        var octant=new short[BattlingArctangent.OctantEntries]; int entry=0;
        foreach (var value in root.GetProperty("octant").EnumerateArray()) octant[entry++]=value.GetInt16();
        var tables=new BattlingFighterTables(new BattlingArctangent(octant),Bytes(root.GetProperty("digital_x")),Bytes(root.GetProperty("digital_y")),Bytes(root.GetProperty("combo_tree")))
        { Rebalanced=root.TryGetProperty("rebalanced",out var rebalanced) && rebalanced.GetBoolean() };
        var sequences=Bytes(root.GetProperty("sequences"));
        var terrains=new List<BattlingTerrain>();
        foreach (var cells in root.GetProperty("terrains").EnumerateArray())
        {
            var words=new uint[cells.GetArrayLength()]; int index=0;
            foreach (var word in cells.EnumerateArray()) words[index++]=word.GetUInt32();
            terrains.Add(new BattlingTerrain(words));
        }

        // The kernel tables of BattlingMath are built on first use; keep that out of the measured calls.
        BattlingMath.Sin(0);
        long bytes=0; int total=0;
        var counts=new List<string>();
        var expectedFighter=new long[fields.Count]; var expectedBlock=new long[blockFields.Count]; var expectedGlobals=new long[globals.Count];
        foreach (var routine in root.GetProperty("routines").EnumerateObject())
        {
            string name=routine.Name; int cases=0; var states=new int[256];
            foreach (var sample in routine.Value.EnumerateArray())
            {
                int subject=sample.GetProperty("s").GetInt32();
                var gears=sample.GetProperty("g");
                var pair=new[] { new BattlingFighter(0,Gear(gears[0])), new BattlingFighter(1,Gear(gears[1])) };
                pair[0].Opponent=pair[1]; pair[1].Opponent=pair[0];
                placeholder[0]=pair[0]; placeholder[1]=pair[1];
                var computer=new BattlingComputer(sequences);
                var blocks=new[] { new BattlingOpponentState(computer), new BattlingOpponentState(computer) };
                var match=new BattlingMatchState(tables,terrains[sample.GetProperty("t").GetInt32()]);
                var before=sample.GetProperty("f"); var beforeBlocks=sample.GetProperty("b"); var beforeGlobals=sample.GetProperty("m");
                for (int slot=0;slot<2;slot++)
                {
                    for (int index=0;index<fields.Count;index++) fields[index].Set(pair[slot],before[slot][index].GetInt64());
                    for (int index=0;index<blockFields.Count;index++) blockFields[index].Set(blocks[slot],beforeBlocks[slot][index].GetInt64());
                }
                for (int index=0;index<globals.Count;index++) globals[index].Set(match,computer,beforeGlobals[index].GetInt64());
                // Blocks are exported in the order of the fighters whose player-two flag selects them (80090cd0).
                BattlingFighter fighter=pair[subject]; var state=blocks[subject];
                string Describe()=>$"{name} case {cases} (subject {subject}, state {beforeBlocks[subject][4].GetInt32()})";
                states[beforeBlocks[subject][4].GetInt32()&0xff]++;
                long start=GC.GetAllocatedBytesForCurrentThread();
                switch (name)
                {
                    case "step": BattlingOpponent.Step(fighter,state,match); break;
                    case "init": BattlingOpponent.Init(fighter,state,match); break;
                    case "practice": BattlingOpponent.Practice(fighter,state,match); break;
                    default: throw new Exception($"The contract has no port for the exported routine {name}.");
                }
                bytes+=GC.GetAllocatedBytesForCurrentThread()-start;

                var changes=sample.GetProperty("d");
                for (int slot=0;slot<2;slot++)
                {
                    Expect(expectedFighter,before[slot],changes[slot]);
                    for (int index=0;index<fields.Count;index++) Check($"Fighter {slot} field {fields[index].Name}",fields[index].Get(pair[slot]),expectedFighter[index],Describe);
                    Expect(expectedBlock,beforeBlocks[slot],changes[2+slot]);
                    for (int index=0;index<blockFields.Count;index++) Check($"Block {slot} field {blockFields[index].Name}",blockFields[index].Get(blocks[slot]),expectedBlock[index],Describe);
                }
                Expect(expectedGlobals,beforeGlobals,changes[4]);
                for (int index=0;index<globals.Count;index++) Check($"Global {globals[index].Name}",globals[index].Get(match,computer),expectedGlobals[index],Describe);
                cases++;
            }
            counts.Add($"{name}_cases={cases}");
            if (name=="step") counts.Add($"step_states={states[0]}/{states[1]}/{states[2]}/{states[3]}");
            total+=cases;
        }
        if (bytes!=0) throw new Exception($"The Battling opponent logic allocated {bytes} bytes.");
        Console.WriteLine($"XENO_TYPED_BATTLING_OPPONENT_PASS {string.Join(' ',counts)} cases={total} fields_per_fighter={fields.Count} block_fields={blockFields.Count} globals={globals.Count} runtime_bytes={bytes}");
    }
}
