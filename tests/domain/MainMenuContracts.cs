// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Xeno.Tests.Domain;

/// <summary>The native main menu against cases produced by the original routines (tests/validate_main_menu.py).</summary>
internal static class MainMenuContracts
{
    private static void Require(bool condition,string message) => ContractHelpers.Require(condition,message);
    public static void Run(string file,string image)
    {
        using var fixture=JsonDocument.Parse(File.ReadAllText(file));var root=fixture.RootElement;int cases=0;
        MenuCatalogSource.Image??=image;var catalog=MenuCatalogSource.MainMenu;
        Require(catalog.Labels.SequenceEqual(new[]{"Exit","File","Gear","Abilities","Items","Equip","Status"}) && catalog.Names[0]=="Fei","The installed main-menu catalogue lost its original order.");

        foreach(var test in root.GetProperty("gates").EnumerateArray())
        {
            bool requested=MainMenuState.Requested(test.GetProperty("pressed").GetInt32(),test.GetProperty("disabled").GetInt32()!=0,test.GetProperty("pending").GetBoolean(),test.GetProperty("control").GetInt32()!=0);
            Require(requested==test.GetProperty("requested").GetBoolean(),"The menu button's request differs from 80078a40: "+test);
            // 80078a98 copies the fe 99 word's low byte into the menu parameter.
            if(requested)Require(test.GetProperty("parameter").GetInt32()==(test.GetProperty("mode").GetInt32()&0xff),"The original menu parameter is not the fe 99 word.");
            cases++;
        }
        foreach(var test in root.GetProperty("ownerships").EnumerateArray())
        {
            // An entity without flag 0x4000 is not the controlled body: its a7 never reaches the test.
            bool controlled=test.GetProperty("controlled").GetBoolean();
            Require(test.GetProperty("ignored").GetBoolean()==!controlled,"The controlled-body test differs from 8009f60c.");
            if(controlled)Require(MainMenuState.OwnsFrame(test.GetProperty("dialogue").GetBoolean(),test.GetProperty("locked").GetBoolean())==test.GetProperty("owned").GetBoolean(),"Frame ownership differs from 8009f5f4: "+test);
            cases++;
        }
        foreach(var test in root.GetProperty("dispatches").EnumerateArray())
        {
            // The original also waits for draw buffer 0 (800adb08), which has no state counterpart.
            if(test.GetProperty("buffer").GetInt32()!=0){Require(!test.GetProperty("served").GetBoolean(),"The original served a request on the odd buffer.");continue;}
            Require(MainMenuState.Dispatchable(test.GetProperty("pending").GetBoolean(),test.GetProperty("flags").GetUInt32())==test.GetProperty("served").GetBoolean(),"Serving the request differs from 800789b8: "+test);
            cases++;
        }
        foreach(var test in root.GetProperty("variants").EnumerateArray())
        {
            // 800798bc over 800b2268 (party Gear graphics), the controlled actor's material word (+0x4c -> +0x14) and fe b7's override.
            Require(Xeno.Field.FieldMenus.Variant(test.GetProperty("override").GetInt32(),test.GetProperty("gear_graphics").GetBoolean(),test.GetProperty("material").GetInt32())==test.GetProperty("variant").GetInt32(),"The body variant differs from 800798bc: "+test);
            cases++;
        }
        foreach(var test in root.GetProperty("opens").EnumerateArray())
        {
            // The remembered cursor is seeded by closing a menu on it.
            var menu=new MainMenuState();var seed=World(new[]{0},0x7ff,0xffff,null);
            Require(menu.Open(seed,0),"The seed menu did not open.");
            for(int target=test.GetProperty("remembered").GetInt32();menu.Cursor!=target;)menu.Press(MainMenuInput.Up);
            Require(menu.Press(MainMenuInput.Cancel)==MainMenuResult.Closed && menu.RememberedCursor==test.GetProperty("remembered").GetInt32(),"Closing did not remember the cursor.");
            int[] party=test.GetProperty("party").EnumerateArray().Select(static value=>value.GetInt32()).ToArray();
            // The roster holds each character once and packs the party; the original bytes may repeat an id or leave holes.
            if(party.Where(static id=>id!=0xff).Distinct().Count()!=party.Count(static id=>id!=0xff) || party.SkipWhile(static id=>id!=0xff).Any(static id=>id!=0xff))continue;
            if(test.GetProperty("mode").GetInt32()!=0)continue; // other menu programs' modes are not this state
            int[] gears=test.GetProperty("gears").EnumerateArray().Select(static value=>value.GetInt32()).ToArray();
            var world=World(party.Where(static id=>id!=0xff).ToArray(),test.GetProperty("available").GetInt32(),test.GetProperty("frame").GetInt32(),gears);
            int[] listed=test.GetProperty("listed").EnumerateArray().Select(static value=>value.GetInt32()).ToArray();
            bool opened=menu.Open(world,test.GetProperty("parameter").GetInt32());
            if(listed.All(static id=>id==0xff)){Require(!opened,"A menu with no listed member opened.");cases++;continue;}
            Require(opened,"The menu refused a listed party: "+test);
            int slot=0;
            foreach(int id in listed){Require(menu.Party[slot]==(id==0xff?-1:id),"The listed party differs from 801c6aa0: "+test);slot++;}
            slot=0;foreach(var flag in test.GetProperty("has_gear").EnumerateArray()){Require(menu.HasGear[slot]==(flag.GetInt32()!=0),"The Gear marks differ from 801c6aa0: "+test);slot++;}
            Require(menu.Members==test.GetProperty("members").GetInt32() && menu.GearMembers==test.GetProperty("gear_members").GetInt32() && menu.Member==test.GetProperty("member").GetInt32() && menu.Cursor==test.GetProperty("cursor").GetInt32(),"The opening counts or cursor differ from 801c6aa0: "+test);
            cases++;
        }
        int steps=0;
        foreach(var test in root.GetProperty("loops").EnumerateArray())
        {
            var menu=new MainMenuState();int parameter=test.GetProperty("parameter").GetInt32(),gearMembers=test.GetProperty("gear_members").GetInt32(),start=test.GetProperty("start").GetInt32();
            var world=World(gearMembers==3?new[]{0,1,2}:new[]{0},0x7ff,0xffff,Enumerable.Range(0,11).Select(id=>id<gearMembers?id:0xff).ToArray());
            // Place the cursor through the remembered value, then reopen with the case's parameter.
            Require(menu.Open(world,0),"The loop menu did not open.");
            while(menu.Cursor!=start)menu.Press(MainMenuInput.Up);
            menu.Press(MainMenuInput.Cancel);Require(menu.Open(world,0) && menu.Cursor==start,"The cursor was not restored.");
            menu.Press(MainMenuInput.Cancel);int remembered=menu.RememberedCursor;
            Require(menu.Open(world,parameter),"The loop menu did not reopen.");
            if(parameter!=0)while(menu.Cursor!=start)menu.Press(MainMenuInput.Up);
            Require(menu.GearMembers==gearMembers,"The fixture's Gear count is not the case's.");
            foreach(var step in test.GetProperty("steps").EnumerateArray())
            {
                int code=step.GetProperty("code").GetInt32(),entered=step.GetProperty("entered").GetInt32();bool buzz=step.GetProperty("buzz").GetBoolean();
                Require(menu.IsOpen,"The native menu closed before the original loop ended.");
                var result=code<=5?menu.Press((MainMenuInput)code):MainMenuResult.None;
                Require((result==MainMenuResult.Refused)==buzz,"The refusal differs from 801c5614: "+step);
                // The dispatcher (801c531c) runs for every confirmed entry; entry 0 is the one that ends the loop.
                Require((entered>=0)==(result==MainMenuResult.Entered || result==MainMenuResult.Closed && code==4),"The dispatch differs from 801c55a0: "+step);
                if(entered>=0 && result==MainMenuResult.Entered)Require(menu.Cursor==entered && entered!=0,"The dispatched entry differs.");
                if(result!=MainMenuResult.Closed)Require(menu.Cursor==step.GetProperty("cursor").GetInt32(),"The cursor differs from 801c55a0: "+step);
                steps++;
            }
            Require(!menu.IsOpen,"The original loop ended but the native menu stayed open.");
            int stored=test.GetProperty("remembered").GetInt32();
            // The fixture seeds 800594cc with 0x77: a set parameter leaves it untouched.
            Require(parameter!=0?stored==0x77 && menu.RememberedCursor==remembered:menu.RememberedCursor==stored,"The remembered cursor differs from 801c5fe4: "+test);
            cases++;
        }
        int statusSteps=0;
        foreach(var test in root.GetProperty("statuses").EnumerateArray())
        {
            int[] party=test.GetProperty("party").EnumerateArray().Select(static value=>value.GetInt32()).Where(static id=>id!=0xff).ToArray();
            var world=World(party,0x7ff,0xffff,null);var menu=new MainMenuState();Require(menu.Open(world,0),"The status menu did not open.");
            var status=new StatusScreenState(catalog.Equipment);Require(status.Open(menu),"The Status screen did not open.");int shown=0;
            foreach(var step in test.GetProperty("steps").EnumerateArray())
            {
                var before=step.GetProperty("before");int code=step.GetProperty("code").GetInt32(),entered=step.GetProperty("entered").GetInt32();
                Require(status.IsOpen && status.Member==before.GetProperty("member").GetInt32() && status.Cursor==before.GetProperty("cursor").GetInt32(),"The Status member or cursor differs from 801e2be4: "+step);
                if(step.GetProperty("shown").GetBoolean())shown++;
                Require(status.Recalculations==shown,"The record was recalculated at a different time than 801e2c94: "+step);
                var result=status.Press(code);
                Require((entered>=0)==(result is StatusScreenResult.Entered or StatusScreenResult.Refused),"The Status dispatch differs: "+step);
                if(entered>=0)Require(status.Cursor==entered && (result==StatusScreenResult.Refused)==(entered==2 && status.Character.Id is 7 or 8),"The Status option differs: "+step);
                // 801e2e5c / 801e2eb8: Equip and Abilities force the member to be shown again.
                if(entered is 0 or 1)status.Returned();
                statusSteps++;
            }
            Require(!status.IsOpen,"The original Status loop ended but the native screen stayed open.");
            cases++;
        }
        Console.WriteLine($"XENO_NATIVE_MAIN_MENU_PASS cases={cases} loop_steps={steps} status_steps={statusSteps}");
    }
    private static XenoWorld World(int[] party,int available,int frame,int[]? gears)
    {
        var world=new XenoWorld {PartyFrameMask=(uint)frame};
        for(int id=0;id<11;id++)
        {
            var member=new CharacterState(id) {Available=(available&(1<<id))!=0,Hp=1,MaxHp=1};
            if(gears!=null && gears[id]!=0xff)member.Gear.Id=gears[id];
            world.Roster.AddInactive(member);
        }
        world.Roster.SetActive(party);return world;
    }
}
