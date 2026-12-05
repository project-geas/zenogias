// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Xeno.Tests.Domain;

/// <summary>The native debug items against 801e31c0 / 801e3510 (tests/validate_debug_items.py).</summary>
internal static class DebugItemContracts
{
    private static void Require(bool condition,string message) => ContractHelpers.Require(condition,message);
    private static XenoWorld Load(JsonElement state)
    {
        var world=new XenoWorld();var banks=new ItemStack[5][];int index=0;
        foreach(var bank in state.GetProperty("banks").EnumerateArray())
        {
            var stacks=banks[index++]=new ItemStack[bank[0].GetArrayLength()];
            for(int slot=0;slot<stacks.Length;slot++)stacks[slot]=new() {Item=bank[0][slot].GetInt32(),Quantity=bank[1][slot].GetInt32()};
        }
        world.Inventory.Categories=banks;int recruited=state.GetProperty("recruited").GetInt32();
        for(int id=0;id<11;id++)
        {
            var member=new CharacterState(id) {Available=(recruited&(1<<id))!=0};var words=state.GetProperty("abilities")[id];var record=state.GetProperty("characters")[id];
            member.Abilities0=words.GetProperty("Abilities0").GetInt32();member.Abilities1=words.GetProperty("Abilities1").GetInt32();member.Abilities2=words.GetProperty("Abilities2").GetInt32();
            member.Abilities3=words.GetProperty("Abilities3").GetInt32();member.GearCommandFlags=words.GetProperty("GearCommandFlags").GetInt32();member.ApPerTurn=words.GetProperty("ApPerTurn").GetInt32();
            FieldItemContracts.Write(member,record);
            world.Roster.AddInactive(member);
        }
        world.GuestRecruited=(recruited&0x800)!=0;
        return world;
    }
    private static void Same(XenoWorld world,JsonElement state,string name)
    {
        int index=0;
        foreach(var bank in state.GetProperty("banks").EnumerateArray())
        {
            var stacks=world.Inventory.Categories[index];
            for(int slot=0;slot<stacks.Length;slot++)Require(stacks[slot].Item==bank[0][slot].GetInt32() && stacks[slot].Quantity==bank[1][slot].GetInt32(),$"Bank {index} slot {slot} differs in {name}: {stacks[slot].Item}x{stacks[slot].Quantity} for {bank[0][slot]}x{bank[1][slot]}");
            index++;
        }
        int recruited=state.GetProperty("recruited").GetInt32();
        Require(world.GuestRecruited==((recruited&0x800)!=0),$"The guest's recruited bit differs in {name}.");
        for(int id=0;id<11;id++)
        {
            var member=world.Roster.Get(id);var words=state.GetProperty("abilities")[id];var record=state.GetProperty("characters")[id];
            Require(member.Available==((recruited&(1<<id))!=0),$"Character {id} recruited differs in {name}.");
            Require(member.Abilities0==words.GetProperty("Abilities0").GetInt32() && member.Abilities1==words.GetProperty("Abilities1").GetInt32() && member.Abilities2==words.GetProperty("Abilities2").GetInt32()
                && member.Abilities3==words.GetProperty("Abilities3").GetInt32() && member.GearCommandFlags==words.GetProperty("GearCommandFlags").GetInt32() && member.ApPerTurn==words.GetProperty("ApPerTurn").GetInt32(),$"Character {id} ability record differs in {name}.");
            Require(member.Hp==record.GetProperty("Hp").GetInt32() && member.Ep==record.GetProperty("Ep").GetInt32(),$"Character {id} resources differ in {name}.");
        }
    }
    public static void Run(string file)
    {
        using var fixture=JsonDocument.Parse(File.ReadAllText(file));var root=fixture.RootElement;
        var catalog=MenuCatalogSource.MainMenu;int effects=0,sessions=0,frames=0;
        foreach(var test in root.GetProperty("effects").EnumerateArray())
        {
            var world=Load(test.GetProperty("before"));var item=catalog.Items[test.GetProperty("item").GetInt32()];
            Require(item.Debug && FieldItemRules.Usable(item,0),"A debug item is not usable from the field menu.");
            Require(!FieldItemRules.Apply(world,world.Roster.Get(test.GetProperty("character").GetInt32()),item),"A debug item was refused.");
            Same(world,test.GetProperty("after"),"effect "+effects);effects++;
        }
        foreach(var test in root.GetProperty("sessions").EnumerateArray())
        {
            string name="session "+sessions;var world=Load(test.GetProperty("before"));
            int[] party=test.GetProperty("party").EnumerateArray().Select(static value=>value.GetInt32()).ToArray();
            world.Roster.SetActive(party.Where(static id=>id!=0xff).ToArray());
            var menu=new MainMenuState();Require(menu.Open(world,0),"The menu did not open.");
            var screen=new ItemsScreenState(catalog.Items);Require(screen.Open(menu),"The Items screen did not open.");
            FieldItemContracts.RunSession(screen,test,name,ref frames);
            Same(world,test.GetProperty("after"),name);
            sessions++;
        }
        Console.WriteLine($"XENO_NATIVE_DEBUG_ITEMS_PASS effects={effects} sessions={sessions} frames={frames}");
    }
}
