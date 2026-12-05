// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Xeno.Tests.Domain;

/// <summary>The native Items screen and field item effects against the original routines (tests/validate_field_items.py).</summary>
internal static class FieldItemContracts
{
    private static void Require(bool condition,string message) => ContractHelpers.Require(condition,message);
    internal static void Write(CharacterState member,JsonElement state)
    {
        member.Hp=state.GetProperty("Hp").GetInt32();member.MaxHp=state.GetProperty("MaxHp").GetInt32();member.Ep=state.GetProperty("Ep").GetInt32();member.MaxEp=state.GetProperty("MaxEp").GetInt32();
        member.Attack=state.GetProperty("Attack").GetInt32();member.Defence=state.GetProperty("Defence").GetInt32();member.Ether=state.GetProperty("Ether").GetInt32();member.EtherDefence=state.GetProperty("EtherDefence").GetInt32();member.WeightExtra=state.GetProperty("WeightExtra").GetInt32();
    }
    private static bool Same(CharacterState member,JsonElement state) =>
        member.Hp==state.GetProperty("Hp").GetInt32() && member.MaxHp==state.GetProperty("MaxHp").GetInt32() && member.Ep==state.GetProperty("Ep").GetInt32() && member.MaxEp==state.GetProperty("MaxEp").GetInt32()
        && member.Attack==state.GetProperty("Attack").GetInt32() && member.Defence==state.GetProperty("Defence").GetInt32() && member.Ether==state.GetProperty("Ether").GetInt32() && member.EtherDefence==state.GetProperty("EtherDefence").GetInt32() && member.WeightExtra==state.GetProperty("WeightExtra").GetInt32();
    public static void Run(string file)
    {
        using var fixture=JsonDocument.Parse(File.ReadAllText(file));var root=fixture.RootElement;
        var catalog=MenuCatalogSource.MainMenu;int effects=0,frames=0,sessions=0;
        foreach(var test in root.GetProperty("effects").EnumerateArray())
        {
            var member=new CharacterState(0);Write(member,test.GetProperty("before"));
            bool refused=FieldItemRules.Apply(member,catalog.Items[test.GetProperty("item").GetInt32()]);
            Require(refused==test.GetProperty("refused").GetBoolean() && Same(member,test.GetProperty("after")),"The item effect differs from 801e31c0: "+test);
            effects++;
        }
        foreach(var test in root.GetProperty("sessions").EnumerateArray())
        {
            var world=new XenoWorld();var bank=new ItemStack[FieldItemRules.Items];
            int slot=0;foreach(var id in test.GetProperty("ids").EnumerateArray())bank[slot++].Item=id.GetInt32();
            slot=0;foreach(var quantity in test.GetProperty("quantities").EnumerateArray())bank[slot++].Quantity=quantity.GetInt32();
            world.Inventory.Categories=[bank];
            int id2=0;foreach(var state in test.GetProperty("characters").EnumerateArray()){var member=new CharacterState(id2++) {Available=true};Write(member,state);world.Roster.AddInactive(member);}
            int[] party=test.GetProperty("party").EnumerateArray().Select(static value=>value.GetInt32()).ToArray();
            // The roster packs the party; the original screen keeps the slots where they are. Compare packed parties only.
            if(party[1]==0xff && party[2]!=0xff)continue;
            world.Roster.SetActive(party.Where(static id=>id!=0xff).ToArray());
            var menu=new MainMenuState();Require(menu.Open(world,test.GetProperty("mode").GetInt32()),"The menu did not open.");
            // The Items screen starts on the menu's first listed slot (work+0x4dc); the fixture's other choices are not reachable.
            if(test.GetProperty("member").GetInt32()!=menu.Member)continue;
            var screen=new ItemsScreenState(catalog.Items);Require(screen.Open(menu),"The Items screen did not open.");
            RunSession(screen,test,$"session {sessions}",ref frames);
            slot=0;foreach(var id in test.GetProperty("final_ids").EnumerateArray()){Require(bank[slot].Item==id.GetInt32(),$"Slot {slot} holds a different item.");slot++;}
            slot=0;foreach(var quantity in test.GetProperty("final_quantities").EnumerateArray()){Require(bank[slot].Quantity==quantity.GetInt32(),$"Slot {slot} holds a different quantity.");slot++;}
            id2=0;foreach(var state in test.GetProperty("final_characters").EnumerateArray()){{var m=world.Roster.Get(id2);Require(Same(m,state),$"Character {id2} differs after session {sessions}: {m.Hp}/{m.MaxHp} {m.Ep}/{m.MaxEp} {m.Attack} {m.Defence} {m.Ether} {m.EtherDefence} {m.WeightExtra} vs {state} party {string.Join(",",party)}");}id2++;}
            sessions++;
        }
        Require(sessions==root.GetProperty("sessions").GetArrayLength(),"A session was not comparable.");
        Console.WriteLine($"XENO_NATIVE_FIELD_ITEMS_PASS effects={effects} sessions={sessions} frames={frames}");
    }
    internal static void RunSession(ItemsScreenState screen,JsonElement test,string name,ref int frames)
    {
        var inputs=new Queue<int>(test.GetProperty("inputs").EnumerateArray().Select(static value=>value.GetInt32()));
        var log=new List<(int,int)>();var sounds=new List<int>();bool open=true;
        while(open)
        {
            int code=inputs.Count!=0?inputs.Dequeue():5;
            if(screen.Listing)log.Add((screen.Cursor,screen.Scroll));
            open=screen.Frame(code);frames++;
            if(screen.Sound==ItemsScreenSound.Used)sounds.Add(0x37);else if(screen.Sound==ItemsScreenSound.Buzz)sounds.Add(4);
        }
        var expected=test.GetProperty("log").EnumerateArray().Select(static entry=>(entry[0].GetInt32(),entry[1].GetInt32())).ToList();
        Require(log.SequenceEqual(expected),$"The cursor trace differs from 801dbe54 in {name}: frame {Enumerable.Range(0,Math.Min(log.Count,expected.Count)).FirstOrDefault(index=>log[index]!=expected[index],-1)} of {log.Count}/{expected.Count}");
        Require(sounds.SequenceEqual(test.GetProperty("sounds").EnumerateArray().Select(static value=>value.GetInt32())),"The use and refusal sounds differ in "+name);
        Require(inputs.Count==test.GetProperty("unread").GetInt32(),"The screen consumed a different number of frames in "+name);
    }
}
