// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Xeno.Tests.Domain;

/// <summary>The native Equip screen against the original routines (tests/validate_menu_equip.py).</summary>
internal static class EquipContracts
{
    private static void Require(bool condition,string message) => ContractHelpers.Require(condition,message);
    private static ItemStack[] Bank(JsonElement source) => ContractHelpers.Bank(source);
    private static XenoWorld Load(JsonElement state)
    {
        var world=new XenoWorld();int id=0;
        foreach(var character in state.GetProperty("characters").EnumerateArray()){var member=CharacterEquipmentContracts.Load(character,id++);member.Available=true;world.Roster.AddInactive(member);}
        world.Inventory.Categories=[new ItemStack[150],Bank(state.GetProperty("weapons")),Bank(state.GetProperty("accessories"))];
        int counter=0;foreach(var value in state.GetProperty("counters").EnumerateArray())world.AmmunitionCounters[counter++]=value.GetInt32();
        return world;
    }
    private static void Same(XenoWorld world,JsonElement state,string name)
    {
        int id=0;
        foreach(var character in state.GetProperty("characters").EnumerateArray())
        {
            int[] actual=CharacterEquipmentContracts.Values(world.Roster.Get(id)),expected=CharacterEquipmentContracts.Values(CharacterEquipmentContracts.Load(character,id));
            Require(actual.SequenceEqual(expected),$"Character {id} differs in {name}: value {Enumerable.Range(0,actual.Length).FirstOrDefault(index=>actual[index]!=expected[index],-1)}");id++;
        }
        for(int category=1;category<=2;category++)
        {
            var bank=world.Inventory.Categories[category];var expected=Bank(state.GetProperty(category==1?"weapons":"accessories"));
            for(int slot=0;slot<bank.Length;slot++)Require(bank[slot].Item==expected[slot].Item && bank[slot].Quantity==expected[slot].Quantity,$"Bank {category} slot {slot} differs in {name}: {bank[slot].Item}x{bank[slot].Quantity} for {expected[slot].Item}x{expected[slot].Quantity}");
        }
        int counter=0;foreach(var value in state.GetProperty("counters").EnumerateArray()){Require(world.AmmunitionCounters[counter]==value.GetInt32(),$"Ammunition counter {counter} differs in {name}.");counter++;}
    }
    public static void Run(string file)
    {
        using var fixture=JsonDocument.Parse(File.ReadAllText(file));var root=fixture.RootElement;
        var equipment=MenuCatalogSource.MainMenu.Equipment;int cases=0,frames=0,sessions=0,recalculations=0;
        int[] ids=new int[CharacterEquipRules.Listed],quantities=new int[CharacterEquipRules.Listed];var snapshot=new EquipSnapshot();
        foreach(var test in root.GetProperty("cases").EnumerateArray())
        {
            string name=test.GetProperty("name").GetString()!;var world=Load(test.GetProperty("before"));
            int row=test.GetProperty("row").GetInt32(),page=test.GetProperty("page").GetInt32();var member=world.Roster.Get(test.GetProperty("character").GetInt32());
            snapshot.Take(member,default);
            int count=CharacterEquipRules.Candidates(equipment,world.Inventory.Categories[page!=0 || row==0?CharacterEquipRules.WeaponBank:CharacterEquipRules.AccessoryBank],member.Id,row,page,snapshot,ids,quantities);
            Require(ids.AsSpan(0,count).SequenceEqual(test.GetProperty("ids").EnumerateArray().Select(static value=>value.GetInt32()).ToArray()) && !ids.AsSpan(count).ContainsAnyExcept(0),"The candidates differ from 801de5cc: "+name);
            Require(quantities.AsSpan(0,count).SequenceEqual(test.GetProperty("quantities").EnumerateArray().Select(static value=>value.GetInt32()).ToArray()) && !quantities.AsSpan(count).ContainsAnyExcept(0),"The candidate quantities differ from 801de5cc: "+name);
            Require(Math.Max(count-CharacterEquipRules.Visible,0)==test.GetProperty("limit").GetInt32(),"The scroll limit differs from 801de5cc: "+name);
            CharacterEquipRules.Field(member,row,page)=ids[test.GetProperty("index").GetInt32()];
            if(test.GetProperty("cancel").GetBoolean())snapshot.Restore(member);
            else
            {
                bool unload=CharacterEquipRules.Confirm(world,member,row,page,snapshot);
                Require((unload?1:0)==test.GetProperty("result").GetInt32() && unload==test.GetProperty("unloaded").GetBoolean(),"The confirm result differs from 801df0d4: "+name);
                if(unload)CharacterEquipRules.Unload(world.Inventory.Categories[CharacterEquipRules.WeaponBank],member);
            }
            Same(world,test.GetProperty("after"),name);cases++;
        }
        foreach(var test in root.GetProperty("sessions").EnumerateArray())
        {
            string name="session "+sessions;var world=Load(test.GetProperty("before"));
            int[] party=test.GetProperty("party").EnumerateArray().Select(static value=>value.GetInt32()).ToArray();
            world.Roster.SetActive(party.Where(static id=>id!=0xff).ToArray());
            var menu=new MainMenuState();Require(menu.Open(world,0),"The menu did not open.");
            var screen=new EquipScreenState(equipment);Require(screen.Open(menu,test.GetProperty("member").GetInt32()),"The Equip screen did not open.");
            var inputs=new Queue<int>(test.GetProperty("inputs").EnumerateArray().Select(static value=>value.GetInt32()));
            var expected=test.GetProperty("log");int frame=0;bool open=true;
            while(open)
            {
                int code=inputs.Count!=0?inputs.Dequeue():5;var now=screen.Shown;var old=screen.Before;
                // Every frame starts from the same cursors, displayed values (T+0xb8) and snapshot values.
                int[] state=[screen.Member,screen.Page,screen.Row,screen.Cursor,screen.Top,screen.ListOpen?1:0,now.Attack,now.Hit,now.Defence,now.Evade,now.Ether,now.EtherDefence,now.Agility,old.Attack,old.Hit,old.Defence,old.Evade,old.Ether,old.EtherDefence,old.Agility];
                Require(frame<expected.GetArrayLength() && state.SequenceEqual(expected[frame].EnumerateArray().Select(static value=>value.GetInt32())),$"Frame {frame} differs from 801e05d0 in {name}: {string.Join(",",state)} for {(frame<expected.GetArrayLength()?expected[frame].ToString():"none")}");
                open=screen.Frame(code);frame++;frames++;
            }
            Require(frame==expected.GetArrayLength() && inputs.Count==test.GetProperty("unread").GetInt32(),"The screen ran a different number of frames in "+name);
            Require(screen.Recalculations==test.GetProperty("recalculations").GetInt32(),$"The screen recalculated {screen.Recalculations} times for {test.GetProperty("recalculations").GetInt32()} in {name}.");
            recalculations+=screen.Recalculations;
            Same(world,test.GetProperty("after"),name);sessions++;
        }
        Console.WriteLine($"XENO_NATIVE_MENU_EQUIP_PASS cases={cases} sessions={sessions} frames={frames} recalculations={recalculations}");
    }
}
