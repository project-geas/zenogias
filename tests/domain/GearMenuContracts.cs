// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Xeno.Tests.Domain;

/// <summary>The native Gear entry against the original routines (tests/validate_menu_gear.py).</summary>
internal static class GearMenuContracts
{
    private static void Require(bool condition,string message) => ContractHelpers.Require(condition,message);
    private static ItemStack[] Bank(JsonElement source) => ContractHelpers.Bank(source);
    internal static XenoWorld Load(JsonElement state)
    {
        var world=new XenoWorld();int id=0;
        foreach(var character in state.GetProperty("characters").EnumerateArray())
        {
            var member=CharacterEquipmentContracts.Load(character,id++);member.Available=true;
            member.Hp=character.GetProperty("Hp").GetInt32();member.MaxHp=character.GetProperty("MaxHp").GetInt32();member.Ep=character.GetProperty("Ep").GetInt32();member.MaxEp=character.GetProperty("MaxEp").GetInt32();
            member.Abilities2=character.GetProperty("Abilities2").GetInt32();member.Abilities3=character.GetProperty("Abilities3").GetInt32();member.GearCommandFlags=character.GetProperty("GearCommandFlags").GetInt32();
            var gear=character.GetProperty("Gear");
            if(gear.ValueKind==JsonValueKind.Null)member.Gear.Id=-1;else member.Gear.ReadSave(gear);
            world.Roster.AddInactive(member);
        }
        foreach(var member in world.Roster.Inactive)world.AssignGear(member,member.Gear.Id);   // each character's Gear is the campaign's record
        foreach(var spare in state.GetProperty("spares").EnumerateArray()){var gear=new GearState();gear.ReadSave(spare);world.RestoreGearRecord(gear);}
        world.Inventory.Categories=[new ItemStack[150],new ItemStack[100],new ItemStack[200],Bank(state.GetProperty("weapons")),Bank(state.GetProperty("accessories"))];
        int counter=0;foreach(var value in state.GetProperty("counters").EnumerateArray())world.AmmunitionCounters[counter++]=value.GetInt32();
        world.RecordOverwrites=(ushort)state.GetProperty("overwrites").GetInt32();
        return world;
    }
    private static void SameGear(GearState gear,JsonElement expected,string name)
    {
        using var memory=new MemoryStream();using(var writer=new Utf8JsonWriter(memory))gear.WriteSave(writer);
        using var actual=JsonDocument.Parse(memory.ToArray());
        foreach(var property in expected.EnumerateObject())
        {
            string value=JsonSerializer.Serialize(actual.RootElement.GetProperty(property.Name)),wanted=JsonSerializer.Serialize(property.Value);
            Require(value==wanted,$"Gear {gear.Id} {property.Name} differs in {name}: {value} for {wanted}");
        }
    }
    /// <summary>The state after a run, member by member; party slots map to the packed roster as the session's party lists them.</summary>
    internal static void Same(XenoWorld world,JsonElement state,string name,int[]? party=null)
    {
        int id=0;
        foreach(var character in state.GetProperty("characters").EnumerateArray())
        {
            var member=world.Roster.Get(id);
            int[] actual=CharacterEquipmentContracts.Values(member),expected=CharacterEquipmentContracts.Values(CharacterEquipmentContracts.Load(character,id));
            Require(actual.SequenceEqual(expected),$"Character {id} differs in {name}: value {Enumerable.Range(0,actual.Length).FirstOrDefault(index=>actual[index]!=expected[index],-1)}");
            Require(member.Hp==character.GetProperty("Hp").GetInt32() && member.Ep==character.GetProperty("Ep").GetInt32(),$"Character {id} HP/EP differ in {name}.");
            Require(member.Abilities2==character.GetProperty("Abilities2").GetInt32() && member.GearCommandFlags==character.GetProperty("GearCommandFlags").GetInt32(),$"Character {id} pilot words differ in {name}: {member.Abilities2:x4}/{member.GearCommandFlags:x4} for {character.GetProperty("Abilities2").GetInt32():x4}/{character.GetProperty("GearCommandFlags").GetInt32():x4}");
            var gear=character.GetProperty("Gear");
            if(gear.ValueKind!=JsonValueKind.Null)SameGear(member.Gear,gear,name);
            id++;
        }
        foreach(var spare in state.GetProperty("spares").EnumerateArray())
        {
            int gear=spare.GetProperty("Id").GetInt32();SameGear(world.Gears[gear],spare,name);
        }
        for(int category=3;category<=4;category++)
        {
            var bank=world.Inventory.Categories[category];var expected=Bank(state.GetProperty(category==3?"weapons":"accessories"));
            for(int slot=0;slot<bank.Length;slot++)Require(bank[slot].Item==expected[slot].Item && bank[slot].Quantity==expected[slot].Quantity,$"Bank {category} slot {slot} differs in {name}: {bank[slot].Item}x{bank[slot].Quantity} for {expected[slot].Item}x{expected[slot].Quantity}");
        }
        int counter=0;foreach(var value in state.GetProperty("counters").EnumerateArray()){Require(world.AmmunitionCounters[counter]==value.GetInt32(),$"Ammunition counter {counter} differs in {name}: {world.AmmunitionCounters[counter]} for {value.GetInt32()}");counter++;}
        if(party!=null)
        {
            var mounted=state.GetProperty("mounted");
            for(int slot=0;slot<party.Length;slot++)if(party[slot]!=0xff)Require(world.Roster.Get(party[slot]).Mounted==(mounted[slot].GetInt32()!=0),$"Slot {slot} mounted differs in {name}.");
        }
    }
    public static void Run(string file)
    {
        using var fixture=JsonDocument.Parse(File.ReadAllText(file));var root=fixture.RootElement;
        var catalog=MenuCatalogSource.MainMenu.Gear!;int recalculations=0;
        foreach(var test in root.GetProperty("recalculations").EnumerateArray())
        {
            string name="recalculation "+recalculations;var world=Load(test.GetProperty("before"));
            var gear=world.Roster.Get(test.GetProperty("holder").GetInt32()).Gear;bool patched=test.GetProperty("patched").GetBoolean();
            catalog.Equipment.RecalculateMenu(world,gear,patched);var shown=GearMenuRules.Display(world,gear,ref patched);
            Same(world,test.GetProperty("after"),name);
            long[] values=[shown.Hp,shown.MaxHp,shown.Defence,shown.EtherDefence,shown.Weight,shown.Fuel,shown.MaxFuel,shown.Attack,shown.Response,shown.Agility,shown.EtherAmp];
            Require(values.SequenceEqual(test.GetProperty("values").EnumerateArray().Select(static value=>value.GetInt64())),$"The Gear page differs from 801e3c2c in {name}: {string.Join(",",values)} for {test.GetProperty("values")}");
            Require(patched==test.GetProperty("patched_after").GetBoolean(),"The pilot table rewrite differs in "+name);
            recalculations++;
        }
        int sessions=0,frames=0;
        static int[] Rows(GearDisplayStats shown) => [shown.Attack,shown.Defence,shown.EtherDefence,shown.Response,shown.Agility,shown.EtherAmp];
        foreach(var test in root.GetProperty("sessions").EnumerateArray())
        {
            string name="session "+sessions;var world=Load(test.GetProperty("before"));
            int[] party=test.GetProperty("party").EnumerateArray().Select(static value=>value.GetInt32()).ToArray();
            world.Roster.SetActive(party.Where(static id=>id!=0xff).ToArray());
            var mounted=test.GetProperty("before").GetProperty("mounted");
            for(int slot=0;slot<party.Length;slot++)if(party[slot]!=0xff)world.Roster.Get(party[slot]).Mounted=mounted[slot].GetInt32()!=0;
            world.GearBodyByte=test.GetProperty("variant").GetInt32();var menu=new MainMenuState();Require(menu.Open(world,0),"The menu did not open in "+name);
            var gear=new GearScreenState(catalog);Require(gear.Open(menu),"The Gear entry did not open in "+name);
            GearEquipScreenState? equip=null;GearAbilitiesScreenState? abilities=null;
            var inputs=new Queue<int>(test.GetProperty("inputs").EnumerateArray().Select(static value=>value.GetInt32()));
            var expected=test.GetProperty("log");var sounds=new List<int>();int frame=0;bool open=true;
            while(open)
            {
                int[] state=equip!=null?[20,equip.Member,equip.Page,equip.Row,equip.Cursor,equip.Top,equip.ListOpen?1:0,..Rows(equip.Shown),..Rows(equip.Before)]
                    :abilities!=null?(abilities.Listing?[0,abilities.Member,abilities.Cursor,..Enumerable.Range(0,AbilityCatalog.Cells).Select(abilities.Flag)]:abilities.Targeting?[1,abilities.Member]:[2])
                    :[10,gear.Member,gear.Cursor,gear.Mounted?1:0,..Rows(gear.Shown)];
                Require(frame<expected.GetArrayLength() && state.SequenceEqual(expected[frame].EnumerateArray().Select(static value=>value.GetInt32())),$"Frame {frame} differs from 801e23cc in {name}: {string.Join(",",state)} for {(frame<expected.GetArrayLength()?expected[frame].ToString():"none")}");
                int code=inputs.Count!=0?inputs.Dequeue():5;frame++;frames++;
                if(equip!=null){if(!equip.Frame(code)){equip=null;gear.Returned();}continue;}
                if(abilities!=null)
                {
                    bool still=abilities.Frame(code);
                    if(abilities.Sound==AbilitiesScreenSound.Used)sounds.Add(0x37);else if(abilities.Sound==AbilitiesScreenSound.Buzz)sounds.Add(4);
                    if(!still){abilities=null;gear.Returned();}
                    continue;
                }
                var result=gear.Press(code);
                if(result==GearScreenResult.Refused)sounds.Add(4);
                if(result==GearScreenResult.Closed)open=false;
                if(result!=GearScreenResult.Entered)continue;
                if(gear.Option==GearOption.Equip){equip=new GearEquipScreenState(catalog.Equipment);Require(equip.Open(menu,gear.Member,gear.Shown),"Gear Equip did not open in "+name);}
                else{abilities=new GearAbilitiesScreenState(catalog,gear.Option==GearOption.Abilities?1:2);Require(abilities.Open(menu,gear.Member),"A Gear list did not open in "+name);}
            }
            Require(frame==expected.GetArrayLength() && inputs.Count==test.GetProperty("unread").GetInt32(),$"The screen ran {frame} frames for {expected.GetArrayLength()} in {name}");
            Require(sounds.SequenceEqual(test.GetProperty("sounds").EnumerateArray().Select(static value=>value.GetInt32())),$"The sounds differ in {name}: {string.Join(",",sounds)} for {test.GetProperty("sounds")}");
            Same(world,test.GetProperty("after"),name,party);sessions++;
        }
        Console.WriteLine($"XENO_NATIVE_MENU_GEAR_PASS recalculations={recalculations} sessions={sessions} frames={frames}");
    }
}
