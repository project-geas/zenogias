// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Xeno.Tests.Domain;

/// <summary>The native Abilities and deathblow lists against the original routines (tests/validate_menu_abilities.py).</summary>
internal static class AbilityMenuContracts
{
    private static void Require(bool condition,string message) => ContractHelpers.Require(condition,message);
    private static CharacterState Member(JsonElement state,int id)
    {
        var member=new CharacterState(id) {Available=true,Hp=state.GetProperty("Hp").GetInt32(),MaxHp=state.GetProperty("MaxHp").GetInt32(),Ep=state.GetProperty("Ep").GetInt32(),MaxEp=state.GetProperty("MaxEp").GetInt32(),
            Ether=state.GetProperty("Ether").GetInt32(),Abilities0=state.GetProperty("Abilities0").GetInt32(),Abilities1=state.GetProperty("Abilities1").GetInt32()};
        int index=0;foreach(var value in state.GetProperty("Proficiency").EnumerateArray())member.Proficiency[index++]=value.GetInt32();
        return member;
    }
    private static XenoWorld Load(JsonElement state)
    {
        var world=new XenoWorld {AdvancedDeathblows=state.GetProperty("advanced").GetBoolean()};int id=0;
        foreach(var character in state.GetProperty("characters").EnumerateArray())world.Roster.AddInactive(Member(character,id++));
        return world;
    }
    private static void Same(XenoWorld world,JsonElement state,string name)
    {
        int id=0;
        foreach(var character in state.GetProperty("characters").EnumerateArray())
        {
            var actual=world.Roster.Get(id);var expected=Member(character,id);
            Require(actual.Hp==expected.Hp && actual.MaxHp==expected.MaxHp && actual.Ep==expected.Ep && actual.MaxEp==expected.MaxEp && actual.Ether==expected.Ether && actual.Abilities0==expected.Abilities0 && actual.Abilities1==expected.Abilities1
                && actual.Proficiency.SequenceEqual(expected.Proficiency),$"Character {id} differs in {name}: HP {actual.Hp}/{actual.MaxHp} EP {actual.Ep} for HP {expected.Hp}/{expected.MaxHp} EP {expected.Ep}");
            id++;
        }
        Require(world.AdvancedDeathblows==state.GetProperty("advanced").GetBoolean(),"The deathblow flag changed in "+name);
    }
    private static MainMenuState Menu(XenoWorld world,JsonElement party)
    {
        world.Roster.SetActive(party.EnumerateArray().Select(static value=>value.GetInt32()).Where(static id=>id!=0xff).ToArray());
        var menu=new MainMenuState();Require(menu.Open(world,0),"The menu did not open.");return menu;
    }
    public static void Run(string file)
    {
        using var fixture=JsonDocument.Parse(File.ReadAllText(file));var root=fixture.RootElement;
        var catalog=MenuCatalogSource.MainMenu.Abilities??throw new Exception("The catalogue has no ability tables.");
        int heals=0,lists=0,progress=0,rows=0,sessions=0,frames=0,skills=0;
        foreach(var test in root.GetProperty("heals").EnumerateArray())
        {
            var world=Load(test.GetProperty("before"));int caster=test.GetProperty("caster").GetInt32(),cell=test.GetProperty("cell").GetInt32();
            AbilityRules.Heal(world.Roster.Get(caster),world.Roster.Get(test.GetProperty("target").GetInt32()),catalog.Ethers[caster][cell].Power);
            Same(world,test.GetProperty("after"),$"801e35bc caster {caster} cell {cell}");heals++;
        }
        foreach(var test in root.GetProperty("lists").EnumerateArray())
        {
            var world=Load(test.GetProperty("state"));var member=world.Roster.Get(test.GetProperty("character").GetInt32());
            int[] flags=Enumerable.Range(0,AbilityCatalog.Cells).Select(cell=>AbilityRules.Flag(catalog,member,cell)).ToArray();
            Require(flags.SequenceEqual(test.GetProperty("flags").EnumerateArray().Select(static value=>value.GetInt32())),$"The cell flags differ from 801dc3d8 for character {member.Id}: {string.Join(",",flags)} for {test.GetProperty("flags")}");
            lists++;
        }
        foreach(var test in root.GetProperty("progress").EnumerateArray())
        {
            var world=Load(test.GetProperty("state"));var member=world.Roster.Get(test.GetProperty("character").GetInt32());int row=test.GetProperty("row").GetInt32();
            int percent=AbilityRules.Progress(member.Proficiency,catalog.Skills[member.Id].Requirements[row],row,world.AdvancedDeathblows);
            Require(percent==test.GetProperty("percent").GetInt32(),$"The learning percentage differs from 801e1418 for character {member.Id} row {row}: {percent} for {test.GetProperty("percent")}");
            progress++;
        }
        foreach(var test in root.GetProperty("rows").EnumerateArray())
        {
            var world=Load(test.GetProperty("state"));var member=world.Roster.Get(test.GetProperty("character").GetInt32());int row=0;
            foreach(var expected in test.GetProperty("rows").EnumerateArray())
            {
                var actual=AbilityRules.Row(catalog,member,row,world.AdvancedDeathblows);
                // The percentage reaches the draw routine only for a row still being learned.
                Require((int)actual.State==expected[0].GetInt32() && actual.Ap==expected[1].GetInt32() && (actual.State!=DeathblowRowState.Learning || actual.Percent==expected[2].GetInt32()),
                    $"Row {row} of character {member.Id} differs from 801e1ac8: {actual.State} AP {actual.Ap} {actual.Percent}% for {expected}");
                row++;
            }
            Require(row==AbilityCatalog.Deathblows,"The deathblow list has thirteen rows.");rows++;
        }
        foreach(var test in root.GetProperty("sessions").EnumerateArray())
        {
            string name="session "+sessions;var world=Load(test.GetProperty("before"));var menu=Menu(world,test.GetProperty("party"));
            var screen=new AbilitiesScreenState(catalog);Require(screen.Open(menu,test.GetProperty("member").GetInt32()),"The Abilities screen did not open.");
            var inputs=new Queue<int>(test.GetProperty("inputs").EnumerateArray().Select(static value=>value.GetInt32()));
            var expected=test.GetProperty("log");var sounds=new List<int>();int frame=0;bool open=true;
            while(open)
            {
                // A list frame is its slot, cell and twelve flags; a use frame its target slot; a closing frame nothing.
                int[] state=screen.Listing?[0,screen.Member,screen.Cursor,..Enumerable.Range(0,AbilityCatalog.Cells).Select(screen.Flag)]:screen.Targeting?[1,screen.Target]:[2];
                Require(frame<expected.GetArrayLength() && state.SequenceEqual(expected[frame].EnumerateArray().Select(static value=>value.GetInt32())),$"Frame {frame} differs from 801ddf24 in {name}: {string.Join(",",state)} for {(frame<expected.GetArrayLength()?expected[frame].ToString():"none")}");
                int code=inputs.Count!=0?inputs.Dequeue():5;frame++;
                // 801de0e4: the opening transition of the main-menu path reads the pad again, so the first frame acts on the second code.
                if(frame<expected.GetArrayLength() && expected[frame][0].GetInt32()==3){code=inputs.Count!=0?inputs.Dequeue():5;frame++;}
                open=screen.Frame(code);frames++;
                if(screen.Sound==AbilitiesScreenSound.Used)sounds.Add(0x37);else if(screen.Sound==AbilitiesScreenSound.Buzz)sounds.Add(4);
            }
            Require(frame==expected.GetArrayLength() && inputs.Count==test.GetProperty("unread").GetInt32(),"The screen ran a different number of frames in "+name);
            Require(sounds.SequenceEqual(test.GetProperty("sounds").EnumerateArray().Select(static value=>value.GetInt32())),"The use and refusal sounds differ from 801dd790 in "+name);
            Same(world,test.GetProperty("after"),name);sessions++;
        }
        foreach(var test in root.GetProperty("skills").EnumerateArray())
        {
            var world=new XenoWorld();for(int id=0;id<MainMenuCatalog.Characters;id++)world.Roster.AddInactive(new CharacterState(id) {Available=true});
            var menu=Menu(world,test.GetProperty("party"));var screen=new SkillsScreenState(catalog);
            bool open=screen.Open(menu,test.GetProperty("member").GetInt32());
            Require(open!=test.GetProperty("refused").GetBoolean(),"The deathblow list's refusal differs from 801e2100.");
            var inputs=new Queue<int>(test.GetProperty("inputs").EnumerateArray().Select(static value=>value.GetInt32()));var log=new List<int>();
            while(open){log.Add(screen.Member);open=screen.Frame(inputs.Count!=0?inputs.Dequeue():5);}
            Require(log.SequenceEqual(test.GetProperty("log").EnumerateArray().Select(static value=>value.GetInt32())) && inputs.Count==test.GetProperty("unread").GetInt32(),$"The member trace differs from 801e20c8 in skills session {skills}.");
            skills++;
        }
        Console.WriteLine($"XENO_NATIVE_MENU_ABILITIES_PASS heals={heals} lists={lists} progress={progress} rows={rows} sessions={sessions} frames={frames} skills={skills}");
    }
}
