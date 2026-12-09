// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Xeno.Battling;

namespace Xeno.Tests.Domain;

/// <summary>Replays owned-retail cases of the Battling fighter routines (tests/validate_battling_fighter.py)
/// through BattlingFighter and BattlingFighterRules: every modelled field of both records, the match globals,
/// the return value and the presentation calls must equal retail, and the per-tick paths must not allocate.</summary>
public static class BattlingFighterContracts
{
    internal sealed record Field(string Name, Func<BattlingFighter,long> Get, Action<BattlingFighter,long> Set);
    internal sealed record Global(string Name, Func<BattlingMatchState,long> Get, Action<BattlingMatchState,long> Set);

    static void Vector(List<Field> fields, string name, Func<BattlingFighter,BattlingVector> get, Action<BattlingFighter,BattlingVector> set)
    {
        fields.Add(new(name+"_x",f=>get(f).X,(f,v)=>{ var vector=get(f); vector.X=(int)v; set(f,vector); }));
        fields.Add(new(name+"_y",f=>get(f).Y,(f,v)=>{ var vector=get(f); vector.Y=(int)v; set(f,vector); }));
        fields.Add(new(name+"_z",f=>get(f).Z,(f,v)=>{ var vector=get(f); vector.Z=(int)v; set(f,vector); }));
    }

    internal static List<Field> Fields()
    {
        var fields=new List<Field>();
        Vector(fields,"position",f=>f.Position,(f,v)=>f.Position=v);
        fields.Add(new("position_w",f=>f.PositionW,(f,v)=>f.PositionW=(int)v));
        Vector(fields,"velocity",f=>f.Velocity,(f,v)=>f.Velocity=v);
        Vector(fields,"impulse",f=>f.Impulse,(f,v)=>f.Impulse=v);
        Vector(fields,"lunge",f=>f.Lunge,(f,v)=>f.Lunge=v);
        fields.Add(new("ground_speed",f=>f.GroundSpeed,(f,v)=>f.GroundSpeed=(int)v));
        fields.Add(new("lunge_speed",f=>f.LungeSpeed,(f,v)=>f.LungeSpeed=(int)v));
        fields.Add(new("stick_magnitude",f=>f.StickMagnitude,(f,v)=>f.StickMagnitude=(int)v));
        fields.Add(new("animation",f=>f.Animation,(f,v)=>f.Animation=(byte)v));
        fields.Add(new("started_animation",f=>f.StartedAnimation,(f,v)=>f.StartedAnimation=(byte)v));
        fields.Add(new("animation_rate",f=>f.AnimationRate,(f,v)=>f.AnimationRate=(byte)v));
        fields.Add(new("event_frame",f=>f.EventFrame,(f,v)=>f.EventFrame=(short)v));
        fields.Add(new("walk_rate",f=>f.WalkRate,(f,v)=>f.WalkRate=(byte)v));
        fields.Add(new("facing",f=>f.Facing,(f,v)=>f.Facing=(int)v));
        fields.Add(new("move_direction",f=>f.MoveDirection,(f,v)=>f.MoveDirection=(int)v));
        Vector(fields,"previous_position",f=>f.PreviousPosition,(f,v)=>f.PreviousPosition=v);
        fields.Add(new("previous_position_w",f=>f.PreviousPositionW,(f,v)=>f.PreviousPositionW=(int)v));
        fields.Add(new("combo_entry",f=>f.ComboEntry,(f,v)=>f.ComboEntry=(sbyte)v));
        fields.Add(new("ramp_left",f=>f.RampLeft,(f,v)=>f.RampLeft=(int)v));
        fields.Add(new("ramp_up",f=>f.RampUp,(f,v)=>f.RampUp=(int)v));
        fields.Add(new("ramp_right",f=>f.RampRight,(f,v)=>f.RampRight=(int)v));
        fields.Add(new("ramp_down",f=>f.RampDown,(f,v)=>f.RampDown=(int)v));
        fields.Add(new("ramp_rise",f=>f.RampRise,(f,v)=>f.RampRise=(int)v));
        fields.Add(new("ramp_fall",f=>f.RampFall,(f,v)=>f.RampFall=(int)v));
        // Perfect Works Build rebalance fields (+0xa0, +0xac, and +0xec below); retail never writes them.
        fields.Add(new("speed_factor",f=>f.SpeedFactor,(f,v)=>f.SpeedFactor=(short)v));
        fields.Add(new("boost_heat",f=>f.BoostHeat,(f,v)=>f.BoostHeat=(int)v));
        fields.Add(new("ground_height",f=>f.GroundHeight,(f,v)=>f.GroundHeight=(int)v));
        fields.Add(new("hp",f=>f.Hp,(f,v)=>f.Hp=(short)v));
        fields.Add(new("heat",f=>f.Heat,(f,v)=>f.Heat=(short)v));
        fields.Add(new("shown_hp",f=>f.ShownHp,(f,v)=>f.ShownHp=(short)v));
        fields.Add(new("overheat_damage",f=>f.OverheatDamage,(f,v)=>f.OverheatDamage=(short)v));
        fields.Add(new("max_hp",f=>f.MaxHp,(f,v)=>f.MaxHp=(short)v));
        fields.Add(new("shot_heat",f=>f.ShotHeat,(f,v)=>f.ShotHeat=(short)v));
        fields.Add(new("hp_bar",f=>f.HpBar,(f,v)=>f.HpBar=(byte)v));
        fields.Add(new("previous_hp_bar",f=>f.PreviousHpBar,(f,v)=>f.PreviousHpBar=(byte)v));
        fields.Add(new("hp_bar_flash",f=>f.HpBarFlash,(f,v)=>f.HpBarFlash=(byte)v));
        fields.Add(new("step_timer",f=>f.StepTimer,(f,v)=>f.StepTimer=(byte)v));
        fields.Add(new("locomotion",f=>f.Locomotion,(f,v)=>f.Locomotion=(byte)v));
        fields.Add(new("action",f=>f.Action,(f,v)=>f.Action=(byte)v));
        fields.Add(new("previous_locomotion",f=>f.PreviousLocomotion,(f,v)=>f.PreviousLocomotion=(byte)v));
        fields.Add(new("hit_stun",f=>f.HitStun,(f,v)=>f.HitStun=(short)v));
        fields.Add(new("down_timer",f=>f.DownTimer,(f,v)=>f.DownTimer=(short)v));
        fields.Add(new("control_angle_base",f=>f.ControlAngleBase,(f,v)=>f.ControlAngleBase=(short)v));
        fields.Add(new("control_angle",f=>f.ControlAngle,(f,v)=>f.ControlAngle=(short)v));
        fields.Add(new("flags",f=>(uint)f.Flags,(f,v)=>f.Flags=(BattlingFighterFlags)(uint)v));
        fields.Add(new("marks",f=>(uint)f.Marks,(f,v)=>f.Marks=(BattlingFighterMarks)(uint)v));
        fields.Add(new("stagger",f=>f.Stagger,(f,v)=>f.Stagger=(int)v));
        fields.Add(new("melee_hit",f=>f.MeleeHit,(f,v)=>f.MeleeHit=(byte)v));
        fields.Add(new("chain_hits",f=>f.ChainHits,(f,v)=>f.ChainHits=(short)v));
        fields.Add(new("turn_offset",f=>f.TurnOffset,(f,v)=>f.TurnOffset=(int)v));
        fields.Add(new("pending_reaction",f=>f.PendingReaction,(f,v)=>f.PendingReaction=(int)v));
        fields.Add(new("attack_damage",f=>f.AttackDamage,(f,v)=>f.AttackDamage=(int)v));
        fields.Add(new("base_facing",f=>f.BaseFacing,(f,v)=>f.BaseFacing=(int)v));
        fields.Add(new("nearest_shot_distance",f=>f.NearestShotDistance,(f,v)=>f.NearestShotDistance=(int)v));
        fields.Add(new("surface_timer",f=>f.SurfaceTimer,(f,v)=>f.SurfaceTimer=(byte)v));
        fields.Add(new("attack_facing",f=>f.AttackFacing,(f,v)=>f.AttackFacing=(short)v));
        fields.Add(new("held_animation",f=>f.HeldAnimation,(f,v)=>f.HeldAnimation=(byte)v));
        fields.Add(new("overheat_alarm",f=>f.OverheatAlarm,(f,v)=>f.OverheatAlarm=(byte)v));
        fields.Add(new("combo_lock",f=>f.ComboLock,(f,v)=>f.ComboLock=(short)v));
        fields.Add(new("stagger_load",f=>f.StaggerLoad,(f,v)=>f.StaggerLoad=(short)v));
        fields.Add(new("hit_flash",f=>f.HitFlash,(f,v)=>f.HitFlash=(byte)v));
        Vector(fields,"body_bottom",f=>f.BodyBottom,(f,v)=>f.BodyBottom=v);
        fields.Add(new("body_bottom_w",f=>f.BodyBottomW,(f,v)=>f.BodyBottomW=(int)v));
        Vector(fields,"body_top",f=>f.BodyTop,(f,v)=>f.BodyTop=v);
        fields.Add(new("body_top_w",f=>f.BodyTopW,(f,v)=>f.BodyTopW=(int)v));
        Vector(fields,"body_centre",f=>f.BodyCentre,(f,v)=>f.BodyCentre=v);
        Vector(fields,"previous_body_top",f=>f.PreviousBodyTop,(f,v)=>f.PreviousBodyTop=v);
        fields.Add(new("previous_body_top_w",f=>f.PreviousBodyTopW,(f,v)=>f.PreviousBodyTopW=(int)v));
        fields.Add(new("damage_taken",f=>f.DamageTaken,(f,v)=>f.DamageTaken=(int)v));
        Vector(fields,"hit_position",f=>f.HitPosition,(f,v)=>f.HitPosition=v);
        fields.Add(new("animation_frame",f=>f.AnimationFrame,(f,v)=>f.AnimationFrame=(short)v));
        fields.Add(new("frames_advanced",f=>f.FramesAdvanced,(f,v)=>f.FramesAdvanced=(short)v));
        fields.Add(new("blend",f=>f.Blend,(f,v)=>f.Blend=(short)v));
        fields.Add(new("animation_clock",f=>f.AnimationClock,(f,v)=>f.AnimationClock=(short)v));
        for (int slot=0;slot<BattlingFighter.QueueLength;slot++) { int at=slot; fields.Add(new("queue_"+at,f=>f.Queue[at],(f,v)=>f.Queue[at]=(byte)v)); }
        fields.Add(new("queue_write",f=>f.QueueWrite,(f,v)=>f.QueueWrite=(byte)v));
        fields.Add(new("queue_read",f=>f.QueueRead,(f,v)=>f.QueueRead=(byte)v));
        fields.Add(new("queue_count",f=>f.QueueCount,(f,v)=>f.QueueCount=(byte)v));
        fields.Add(new("combo_state",f=>f.ComboState,(f,v)=>f.ComboState=(byte)v));
        fields.Add(new("move_speed",f=>f.MoveSpeed,(f,v)=>f.MoveSpeed=(short)v));
        fields.Add(new("animation_speed",f=>f.AnimationSpeed,(f,v)=>f.AnimationSpeed=(short)v));
        fields.Add(new("base_animation_speed",f=>f.BaseAnimationSpeed,(f,v)=>f.BaseAnimationSpeed=(short)v));
        fields.Add(new("shot_overheat_damage",f=>f.ShotOverheatDamage,(f,v)=>f.ShotOverheatDamage=(int)v));
        fields.Add(new("boost_overheat_damage",f=>f.BoostOverheatDamage,(f,v)=>f.BoostOverheatDamage=(int)v));
        fields.Add(new("shots_fired",f=>f.ShotsFired,(f,v)=>f.ShotsFired=(int)v));
        fields.Add(new("attack_presses",f=>f.AttackPresses,(f,v)=>f.AttackPresses=(int)v));
        fields.Add(new("hits_taken",f=>f.HitsTaken,(f,v)=>f.HitsTaken=(short)v));
        return fields;
    }

    internal static List<Global> Globals()=>new()
    {
        new("distance_xz",m=>m.DistanceXZ,(m,v)=>m.DistanceXZ=(int)v),
        new("distance",m=>m.Distance,(m,v)=>m.Distance=(int)v),
        new("bearing",m=>m.Bearing,(m,v)=>m.Bearing=(int)v),
        new("game_kind",m=>m.GameKind,(m,v)=>m.GameKind=(int)v),
        new("program_state",m=>m.ProgramState,(m,v)=>m.ProgramState=(int)v),
        new("hp_floor",m=>m.HpFloor,(m,v)=>m.HpFloor=(byte)v),
        new("tether",m=>m.Tether,(m,v)=>m.Tether=(byte)v),
        new("camera_side",m=>m.CameraSide,(m,v)=>m.CameraSide=(byte)v),
        new("motion_speed",m=>m.MotionSpeed,(m,v)=>m.MotionSpeed=(int)v),
        new("control_enabled",m=>m.ControlEnabled,(m,v)=>m.ControlEnabled=(byte)v),
        new("camera_divisor",m=>m.CameraDivisor,(m,v)=>m.CameraDivisor=(byte)v),
        new("seed",m=>m.Random.Seed,(m,v)=>m.Random.Seed=(uint)v),
        new("readout_0_state",m=>m.Readouts[0].ComboState,(m,v)=>m.Readouts[0].ComboState=(byte)v),
        new("readout_0_damage",m=>m.Readouts[0].Damage,(m,v)=>m.Readouts[0].Damage=(byte)v),
        new("readout_1_state",m=>m.Readouts[1].ComboState,(m,v)=>m.Readouts[1].ComboState=(byte)v),
        new("readout_1_damage",m=>m.Readouts[1].Damage,(m,v)=>m.Readouts[1].Damage=(byte)v),
    };

    static byte[] Bytes(JsonElement list)
    {
        var bytes=new byte[list.GetArrayLength()]; int index=0;
        foreach (var value in list.EnumerateArray()) bytes[index++]=value.GetByte();
        return bytes;
    }

    static BattlingGearRules Gear(JsonElement values)
    {
        // id, class bits, power percent, shot power, body radius, 15 damages, 15 combo records.
        var gear=new BattlingGearRules { Id=values[0].GetByte(), ClassBits=values[1].GetByte(), PowerPercent=values[2].GetInt16(), ShotPower=values[3].GetByte(), BodyRadius=values[4].GetByte(),
            // HP (+2) and the rebalance rule bytes (+0x1b..+0x1f).
            Hp=values[80].GetUInt16(), BoostHeat=values[81].GetByte(), RampRise=values[82].GetByte(), RampFall=values[83].GetByte(), ShotHeatEighths=values[84].GetByte(), KnockDownLoad=values[85].GetByte() };
        for (int state=0;state<BattlingGearRules.ComboStates;state++)
        {
            gear.MoveDamage[state]=values[5+state].GetByte();
            int at=20+state*4;
            gear.Combos[state]=new BattlingComboEntry { Attack=values[at].GetByte(), Lunge=values[at+1].GetByte(), Trail=values[at+2].GetByte(), Class=values[at+3].GetByte() };
        }
        return gear;
    }

    internal static void Schema(JsonElement names, IReadOnlyList<string> expected, string what)
    {
        if (names.GetArrayLength()!=expected.Count) throw new Exception($"The exported {what} schema has {names.GetArrayLength()} fields, the contract {expected.Count}.");
        for (int index=0;index<expected.Count;index++)
            if (names[index].GetString()!=expected[index]) throw new Exception($"The exported {what} field {index} is {names[index].GetString()}, the contract expects {expected[index]}.");
    }

    public static void Run(string file)
    {
        using var fixture=JsonDocument.Parse(File.ReadAllText(file));
        var root=fixture.RootElement;
        var fields=Fields(); var globals=Globals();
        var schema=root.GetProperty("schema");
        Schema(schema.GetProperty("fighter"),fields.ConvertAll(static field=>field.Name),"fighter");
        Schema(schema.GetProperty("globals"),globals.ConvertAll(static global=>global.Name),"global");
        if (schema.GetProperty("gear").GetArrayLength()!=86) throw new Exception("The exported Gear schema changed.");

        var octant=new short[BattlingArctangent.OctantEntries]; int entry=0;
        foreach (var value in root.GetProperty("octant").EnumerateArray()) octant[entry++]=value.GetInt16();
        var tables=new BattlingFighterTables(new BattlingArctangent(octant),Bytes(root.GetProperty("digital_x")),Bytes(root.GetProperty("digital_y")),Bytes(root.GetProperty("combo_tree")))
        { Rebalanced=root.TryGetProperty("rebalanced",out var rebalanced) && rebalanced.GetBoolean() };
        var terrains=new List<BattlingTerrain>();
        foreach (var cells in root.GetProperty("terrains").EnumerateArray())
        {
            var words=new uint[cells.GetArrayLength()]; int index=0;
            foreach (var word in cells.EnumerateArray()) words[index++]=word.GetUInt32();
            terrains.Add(new BattlingTerrain(words));
        }

        // The sine tables are built on first use; keep that out of the measured calls.
        BattlingMath.Sin(0);
        long bytes=0; int total=0, events=0;
        var counts=new List<string>();
        var expectedFighter=new long[fields.Count]; var expectedGlobals=new long[globals.Count];
        foreach (var routine in root.GetProperty("routines").EnumerateObject())
        {
            string name=routine.Name; int cases=0;
            foreach (var sample in routine.Value.EnumerateArray())
            {
                int subject=sample.GetProperty("s").GetInt32();
                var gears=sample.GetProperty("g");
                var pair=new[] { new BattlingFighter(0,Gear(gears[0])), new BattlingFighter(1,Gear(gears[1])) };
                pair[0].Opponent=pair[1]; pair[1].Opponent=pair[0];
                var match=new BattlingMatchState(tables,terrains[sample.GetProperty("t").GetInt32()]);
                var before=sample.GetProperty("f");
                for (int slot=0;slot<2;slot++)
                    for (int index=0;index<fields.Count;index++) fields[index].Set(pair[slot],before[slot][index].GetInt64());
                var beforeGlobals=sample.GetProperty("m");
                for (int index=0;index<globals.Count;index++) globals[index].Set(match,beforeGlobals[index].GetInt64());
                BattlingFighter fighter=pair[subject];
                long result=sample.GetProperty("r").GetInt64(), actual=result;
                bool hasArguments=sample.TryGetProperty("a",out var arguments);
                string Describe()=>$"{name} case {cases} (subject {subject})";

                long start;
                switch (name)
                {
                    case "queue":
                    {
                        int operation=arguments[0].GetInt32(); byte command=arguments[1].GetByte();
                        start=GC.GetAllocatedBytesForCurrentThread();
                        if (operation==0) fighter.Push(command); else if (operation==1) actual=fighter.Pop(); else fighter.ClearQueue();
                        bytes+=GC.GetAllocatedBytesForCurrentThread()-start;
                        if (operation!=1) actual=result;
                        break;
                    }
                    case "reset":
                        start=GC.GetAllocatedBytesForCurrentThread(); BattlingFighterRules.Reset(fighter,match); bytes+=GC.GetAllocatedBytesForCurrentThread()-start;
                        break;
                    case "step":
                        start=GC.GetAllocatedBytesForCurrentThread(); BattlingFighterRules.QuickStep(fighter,match); bytes+=GC.GetAllocatedBytesForCurrentThread()-start;
                        break;
                    case "input":
                    {
                        var pad=new BattlingPad { Held=arguments[0].GetUInt16(), Pressed=arguments[1].GetUInt16(), Analog=arguments[2].GetInt32()!=0, AxisX=arguments[3].GetByte(), AxisY=arguments[4].GetByte() };
                        start=GC.GetAllocatedBytesForCurrentThread(); BattlingFighterRules.Input(fighter,match,in pad); bytes+=GC.GetAllocatedBytesForCurrentThread()-start;
                        break;
                    }
                    case "heat":
                    {
                        int cost=arguments[0].GetInt32(), kind=arguments[1].GetInt32();
                        start=GC.GetAllocatedBytesForCurrentThread(); bool paid=BattlingFighterRules.PayHeat(fighter,match,cost,kind); bytes+=GC.GetAllocatedBytesForCurrentThread()-start;
                        actual=paid?1:0;
                        break;
                    }
                    case "timers":
                        start=GC.GetAllocatedBytesForCurrentThread(); BattlingFighterRules.Timers(fighter,match); bytes+=GC.GetAllocatedBytesForCurrentThread()-start;
                        break;
                    case "reaction":
                        start=GC.GetAllocatedBytesForCurrentThread(); BattlingFighterRules.HitReaction(fighter,match); bytes+=GC.GetAllocatedBytesForCurrentThread()-start;
                        break;
                    case "commands":
                        start=GC.GetAllocatedBytesForCurrentThread(); BattlingFighterRules.Commands(fighter,match); bytes+=GC.GetAllocatedBytesForCurrentThread()-start;
                        break;
                    case "velocity":
                        start=GC.GetAllocatedBytesForCurrentThread(); BattlingFighterRules.Velocity(fighter,match); bytes+=GC.GetAllocatedBytesForCurrentThread()-start;
                        break;
                    case "select":
                    {
                        var lineStart=new BattlingVector(arguments[0].GetInt32(),arguments[1].GetInt32(),arguments[2].GetInt32());
                        var lineEnd=new BattlingVector(arguments[3].GetInt32(),arguments[4].GetInt32(),arguments[5].GetInt32());
                        start=GC.GetAllocatedBytesForCurrentThread();
                        actual=BattlingFighterRules.SelectPushPoint(in lineStart,in lineEnd,fighter,out bool bottom);
                        bytes+=GC.GetAllocatedBytesForCurrentThread()-start;
                        if (bottom!=(arguments[6].GetInt32()!=0)) throw new Exception($"The push point differs from retail 80078704 in {Describe()}.");
                        break;
                    }
                    case "push":
                        start=GC.GetAllocatedBytesForCurrentThread(); BattlingFighterRules.Push(pair[0],pair[1],match); bytes+=GC.GetAllocatedBytesForCurrentThread()-start;
                        break;
                    case "ground":
                        start=GC.GetAllocatedBytesForCurrentThread(); BattlingFighterRules.Ground(fighter,match); bytes+=GC.GetAllocatedBytesForCurrentThread()-start;
                        break;
                    default:
                        throw new Exception($"The contract has no port for the exported routine {name}.");
                }
                // Only these routines have a meaningful return value.
                if (name is "heat" or "select" || name=="queue" && hasArguments && arguments[0].GetInt32()==1)
                    if (actual!=result) throw new Exception($"The result differs from retail in {Describe()}: {actual} != {result}.");

                var changes=sample.GetProperty("d");
                for (int slot=0;slot<2;slot++)
                {
                    for (int index=0;index<fields.Count;index++) expectedFighter[index]=before[slot][index].GetInt64();
                    var changed=changes[slot];
                    for (int index=0;index<changed.GetArrayLength();index+=2) expectedFighter[changed[index].GetInt32()]=changed[index+1].GetInt64();
                    for (int index=0;index<fields.Count;index++)
                    {
                        long value=fields[index].Get(pair[slot]);
                        if (value!=expectedFighter[index]) throw new Exception($"Fighter {slot} field {fields[index].Name} differs from retail in {Describe()}: {value} != {expectedFighter[index]} (before {before[slot][index].GetInt64()}).");
                    }
                }
                for (int index=0;index<globals.Count;index++) expectedGlobals[index]=beforeGlobals[index].GetInt64();
                var changedGlobals=changes[2];
                for (int index=0;index<changedGlobals.GetArrayLength();index+=2) expectedGlobals[changedGlobals[index].GetInt32()]=changedGlobals[index+1].GetInt64();
                for (int index=0;index<globals.Count;index++)
                {
                    long value=globals[index].Get(match);
                    if (value!=expectedGlobals[index]) throw new Exception($"Global {globals[index].Name} differs from retail in {Describe()}: {value} != {expectedGlobals[index]}.");
                }
                var calls=sample.GetProperty("e");
                if (calls.GetArrayLength()!=match.EventCount*5) throw new Exception($"The presentation calls differ from retail in {Describe()}: {match.EventCount} != {calls.GetArrayLength()/5}.");
                for (int index=0;index<match.EventCount;index++)
                {
                    ref readonly BattlingPresentationEvent call=ref match.Events[index];
                    int at=index*5;
                    if ((int)call.Kind!=calls[at].GetInt32() || call.Fighter!=calls[at+1].GetInt32() || (int)call.Anchor!=calls[at+2].GetInt32() || call.Parameter!=calls[at+3].GetInt32() || call.Flag!=calls[at+4].GetInt32())
                        throw new Exception($"Presentation call {index} differs from retail in {Describe()}: {call.Kind} fighter {call.Fighter} anchor {call.Anchor} {call.Parameter} {call.Flag}.");
                    events++;
                }
                cases++;
            }
            counts.Add($"{name}_cases={cases}");
            total+=cases;
        }
        if (bytes!=0) throw new Exception($"The Battling fighter rules allocated {bytes} bytes.");
        Console.WriteLine($"XENO_TYPED_BATTLING_FIGHTER_PASS {string.Join(' ',counts)} cases={total} fields_per_fighter={fields.Count} globals={globals.Count} presentation_events={events} runtime_bytes={bytes}");
    }
}
