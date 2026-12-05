// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Xeno.Tests.Domain;

/// <summary>The native File entry against the original loop (tests/validate_menu_file.py).</summary>
internal static class MainMenuFileContracts
{
    private static void Require(bool condition,string message) => ContractHelpers.Require(condition,message);
    public static void Run(string file)
    {
        using var fixture=JsonDocument.Parse(File.ReadAllText(file));int sessions=0,frames=0,chosen=0;
        foreach(var test in fixture.RootElement.GetProperty("sessions").EnumerateArray())
        {
            var world=new XenoWorld();var member=new CharacterState(0) {Available=true};world.Roster.AddInactive(member);world.Roster.SetActive(new[]{0});
            var menu=new MainMenuState();Require(menu.Open(world,test.GetProperty("request").GetInt32()),"The menu did not open.");
            var screen=new FileScreenState();Require(screen.Open(menu),"The File entry did not open.");
            var inputs=new System.Collections.Generic.Queue<int>(test.GetProperty("inputs").EnumerateArray().Select(static value=>value.GetInt32()));
            var log=test.GetProperty("log");var picked=test.GetProperty("chosen");int frame=0;bool open=true;
            while(open)
            {
                Require(frame<log.GetArrayLength() && screen.Cursor==log[frame][0].GetInt32(),$"Frame {frame} cursor {screen.Cursor} differs from 801d9f98 in session {sessions}.");
                int code=inputs.Count!=0?inputs.Dequeue():5;frame++;frames++;
                var result=screen.Press(code);
                if(result==FileScreenResult.Chosen){Require(picked.GetArrayLength()==1 && picked[0].GetInt32()==screen.Cursor,$"Session {sessions} chose {screen.Option}.");chosen++;}
                open=screen.IsOpen;
            }
            Require(frame==log.GetArrayLength() && inputs.Count==test.GetProperty("unread").GetInt32(),$"Session {sessions} ran {frame} frames for {log.GetArrayLength()}.");
            Require(picked.GetArrayLength()==0 || chosen>0,"An operation was missed.");
            sessions++;
        }
        Console.WriteLine($"XENO_NATIVE_MENU_FILE_PASS sessions={sessions} frames={frames} operations={chosen}");
    }
}
