// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text.Json;

namespace Xeno;

/// <summary>
/// One cell of a character's Ether/Chi list as the menu reads it: ether row +0 bit 0 (whole party), +0x13 (EP cost), and
/// the power byte the field heal multiplies by. That byte is +0x11 of row (cell) of the technique block's first table,
/// the attack rows, not of the ether row: 801e35bc indexes the block without the ether offset.
/// </summary>
public readonly record struct FieldEther(string Name,string Description,int Cost,bool Party,int Power);
/// <summary>A character's deathblow rows: names, the AP cost of the first seven (attack row 7+i, +0x17) and the seven proficiency requirements of each.</summary>
public sealed record DeathblowTable(string[] Names,int[] Ap,int[][] Requirements);
public enum DeathblowRowState : byte { Hidden,Learned,Learning }
/// <summary>One row as 801e1ac8 hands it to its draw routine: AP is -1 where the original draws a blank.</summary>
public readonly record struct DeathblowRow(DeathblowRowState State,string Name,int Ap,int Percent);

/// <summary>The ether and deathblow tables of the menu program (catalogue fields Ethers, EtherUsable, Deathblows).</summary>
public sealed class AbilityCatalog
{
    public const int Cells=12,Deathblows=13,Proficiencies=7;
    public FieldEther[][] Ethers { get; }
    /// <summary>801e97f0: per character, bit (1 &lt;&lt; cell) marks an ether that works outside battle.</summary>
    public int[] Usable { get; }
    public DeathblowTable[] Skills { get; }
    /// <summary>801e97ac: the button glyphs of each deathblow row (0xf9 Cross, 0xfa Triangle, 0xfb Square); none before the catalogue had them.</summary>
    public int[][]? Buttons { get; }
    public AbilityCatalog(JsonElement ethers,JsonElement usable,JsonElement deathblows,JsonElement? buttons=null)
    {
        if(buttons is { } rows)
        {
            Buttons=rows.Deserialize<int[][]>()!;
            if(Buttons.Length!=Deathblows || Array.Exists(Buttons,static row=>row.Length>5 || Array.Exists(row,static glyph=>glyph is <0xf9 or >0xfb)))throw new ArgumentException("The original deathblow buttons are thirteen rows of up to five button glyphs.");
        }
        Usable=usable.Deserialize<int[]>()!;
        if(ethers.GetArrayLength()!=MainMenuCatalog.Characters || Usable.Length!=MainMenuCatalog.Characters || deathblows.GetArrayLength()!=MainMenuCatalog.Characters)throw new ArgumentException("The ability tables cover the eleven original characters.");
        Ethers=new FieldEther[MainMenuCatalog.Characters][];Skills=new DeathblowTable[MainMenuCatalog.Characters];int id=0;
        foreach(var list in ethers.EnumerateArray())
        {
            if(list.GetArrayLength()!=Cells)throw new ArgumentException("The original ether list has twelve cells.");
            var cells=Ethers[id++]=new FieldEther[Cells];int cell=0;
            foreach(var ether in list.EnumerateArray())
                cells[cell++]=new(ether.GetProperty("Name").GetString()!,ether.GetProperty("Description").GetString()!,ether.GetProperty("Cost").GetInt32(),ether.GetProperty("Party").GetBoolean(),ether.GetProperty("Power").GetInt32());
        }
        id=0;
        foreach(var table in deathblows.EnumerateArray())
        {
            var skills=Skills[id++]=new(table.GetProperty("Names").Deserialize<string[]>()!,table.GetProperty("Ap").Deserialize<int[]>()!,table.GetProperty("Requirements").Deserialize<int[][]>()!);
            if(skills.Names.Length!=Deathblows || skills.Ap.Length!=7 || skills.Requirements.Length!=Deathblows || Array.Exists(skills.Requirements,static row=>row.Length!=Proficiencies))throw new ArgumentException("The original deathblow list has thirteen rows of seven requirements.");
        }
    }
}

/// <summary>The rules of the Abilities list (801ddf24) and of the deathblow list (801e20c8) outside their loops.</summary>
public static class AbilityRules
{
    public const int Shown=0x01,Enabled=0x80;
    /// <summary>801c8640: list entry i of a learned mask is bit 0x8000 &gt;&gt; i (table 801e96c8).</summary>
    public static bool Learned(int mask,int index) => (mask&(0x8000>>index))!=0;

    /// <summary>
    /// 801dc3d8: the flag byte of one cell ([work+0x430]+0x1084+cell). 0 is an empty cell, 1 a listed one, 0x81 one that
    /// confirm may use: its bit is in the usable mask (801c865c, 1 &lt;&lt; cell) and the resource is not below the cost.
    /// The mask, the usable bits, the resource and the cost are the caller's, so the Gear lists can use the same rule.
    /// </summary>
    public static int Flag(int learned,int usable,int cell,long resource,int cost) =>
        !Learned(learned,cell)?0:(usable&(1<<cell))!=0 && resource>=cost?Shown|Enabled:Shown;
    /// <summary>The cell flag of a character's Ether/Chi list (mode 0): mask record +2, table 801e97f0, EP against row +0x13.</summary>
    public static int Flag(AbilityCatalog catalog,CharacterState member,int cell) =>
        Flag(member.Abilities1,catalog.Usable[member.Id],cell,member.Ep,catalog.Ethers[member.Id][cell].Cost);

    /// <summary>
    /// 801e35bc in mode 0: the target's HP rises by the caster's ether stat (+0x5b) times the power byte, as a 16-bit sum
    /// that wraps before it is held to the maximum.
    /// </summary>
    public static void Heal(CharacterState caster,CharacterState target,int power)
    {
        long sum=(target.Hp+caster.Ether*power)&0xffff;
        target.Hp=target.MaxHp<sum?target.MaxHp:sum;
    }

    /// <summary>
    /// 801e1418: how far a deathblow is learned, 0..100. Rows from 7 need bit 0x4000 of [8005a39c]+22b6. Each non-zero
    /// requirement counts; one of 0xffff, or a proficiency of zero, adds nothing; the others add proficiency*100/requirement
    /// held to 100. The result is the sum over the counted requirements.
    /// </summary>
    public static int Progress(ReadOnlySpan<int> proficiency,ReadOnlySpan<int> requirements,int row,bool advanced)
    {
        if(row>=7 && !advanced)return 0;
        int sum=0,counted=0;
        for(int index=0;index<AbilityCatalog.Proficiencies;index++)
        {
            int requirement=requirements[index],value=proficiency[index];
            if(requirement==0)continue;
            counted++;
            if(value==0 || requirement==0xffff)continue;
            sum+=Math.Min((int)((uint)(value*100)/(uint)requirement),100);
        }
        return counted!=0?sum/counted:0;
    }

    /// <summary>
    /// 801e1ac8: a learned row (mask record +0) shows its name and, for the first seven, its AP cost; any other row shows
    /// its name and percentage once that reaches 50, and is hidden below.
    /// </summary>
    public static DeathblowRow Row(AbilityCatalog catalog,CharacterState member,int row,bool advanced)
    {
        var table=catalog.Skills[member.Id];
        if(Learned(member.Abilities0,row))return new(DeathblowRowState.Learned,table.Names[row],row<7?table.Ap[row]:-1,0);
        int percent=Progress(member.Proficiency,table.Requirements[row],row,advanced);
        return percent>=50?new(DeathblowRowState.Learning,table.Names[row],-1,percent):new(DeathblowRowState.Hidden,"",-1,percent);
    }
    /// <summary>801e1544 state 1: a learned row's buttons, in order; empty when the catalogue predates them.</summary>
    public static string Buttons(AbilityCatalog catalog,int row)
    {
        if(catalog.Buttons is not { } rows)return "";
        var text=new System.Text.StringBuilder();
        foreach(int glyph in rows[row])text.Append(glyph switch { 0xf9=>'\u2715',0xfa=>'\u25b3',_=>'\u25a1' });
        return text.ToString();
    }
    /// <summary>801e2100: the deathblow list buzzes for characters 7 and 8, and its member switch passes over them.</summary>
    public static bool Listless(int character) => character is 7 or 8;
}

public enum AbilitiesScreenSound : byte { None,Used,Buzz }

/// <summary>
/// The Abilities entry (801de29c -> 801ddf24 in mode 0) and the Status screen's Abilities option: a member's Ether/Chi
/// list in twelve cells, two to a row. Confirm on an enabled cell runs 801dd790: a target cursor over the listed party
/// slots (the whole party for an ether with row bit 0), each confirm healing the targets that are not at full HP and
/// charging the EP cost once. One <see cref="Frame"/> is one original frame with its input code (8 for none). The roster
/// records are edited in place; this state holds cursors only.
/// </summary>
public sealed class AbilitiesScreenState
{
    public const int NoInput=8,Columns=2;
    private enum Phase : byte { Closed,List,Target,Leave }
    private Phase _phase;
    private readonly AbilityCatalog _catalog;
    private readonly int[] _party=new int[MainMenuState.PartySlots];
    private XenoWorld? _world;
    private int _start;
    public AbilitiesScreenState(AbilityCatalog catalog) { _catalog=catalog; }
    public bool IsOpen => _phase!=Phase.Closed;
    public bool Listing => _phase==Phase.List;
    public bool Targeting => _phase==Phase.Target;
    /// <summary>The use window is closing: the original spends frames whose input is dropped.</summary>
    public bool Settling => _phase==Phase.Leave || _phase==Phase.Target && Short;
    /// <summary>The party slot whose list is shown (s2). The menu's own member (work+0x4dc) is never rewritten.</summary>
    public int Member { get; private set; }
    /// <summary>s1: the cell, row*2+column. It may rest on an empty cell and is kept across members.</summary>
    public int Cursor { get; private set; }
    /// <summary>s7 of 801dd790: the party slot the next use heals; whole-party ethers reach every listed slot.</summary>
    public int Target { get; private set; }
    public int TargetMask { get; private set; }
    public AbilitiesScreenSound Sound { get; private set; }
    public CharacterState Character => _world!.Roster.Get(_party[Member]);
    public FieldEther Ether(int cell) => _catalog.Ethers[Character.Id][cell];
    public FieldEther Using => Ether(Cursor);
    public int Flag(int cell) => AbilityRules.Flag(_catalog,Character,cell);
    /// <summary>801ddab8: the caster's EP no longer covers the cost, which ends the use window before its input is read.</summary>
    private bool Short => Character.Ep-Using.Cost<0;

    /// <summary>801ddf24: the list opens on the given slot with the cursor on the first cell.</summary>
    public bool Open(MainMenuState menu,int member)
    {
        if(IsOpen || menu.Campaign is not { } world || (uint)member>=MainMenuState.PartySlots || menu.Party[member]<0)return false;
        _world=world;menu.Party.CopyTo(_party);Member=member;_start=menu.Member;Cursor=0;Target=_start;TargetMask=0;_phase=Phase.List;Sound=AbilitiesScreenSound.None;return true;
    }
    /// <summary>801d9704 with its third argument clear: the next or previous listed slot, wrapping.</summary>
    private int Step(int slot,int direction) => MainMenuState.StepParty(_party,slot,direction);
    private int Mask()
    {
        if(!Using.Party)return 1<<Target;
        int mask=0;for(int slot=0;slot<_party.Length;slot++)if(_party[slot]>=0)mask|=1<<slot;
        return mask;
    }
    /// <summary>One original frame. Returns false once the screen has been left.</summary>
    public bool Frame(int code)
    {
        Sound=AbilitiesScreenSound.None;
        switch(_phase)
        {
            case Phase.Closed:return false;
            // 801dde98: the closing window reads the pad once more and drops it.
            case Phase.Leave:_phase=Phase.List;return true;
            case Phase.Target:FrameTarget(code);return true;
        }
        // Jump table 801c512c. No direction wraps; Right is a plain step, so it crosses to the next row.
        switch(code)
        {
            case 0:Cursor=Math.Min(Cursor+1,AbilityCatalog.Cells-1);break;
            case 2:Cursor=Math.Max(Cursor-1,0);break;
            case 1:if(Cursor+Columns<AbilityCatalog.Cells)Cursor+=Columns;break;
            case 3:if(Cursor-Columns>=0)Cursor-=Columns;break;
            case 9:Member=Step(Member,1);break;
            case 10:Member=Step(Member,-1);break;
            case 5:_phase=Phase.Closed;_world=null;return false;
            case 4:
                // 801de154: a cell without flag 0x80 does nothing, silently. Every use starts on the menu's member.
                if((Flag(Cursor)&AbilityRules.Enabled)==0)break;
                Target=_start;TargetMask=Mask();_phase=Phase.Target;break;
        }
        return true;
    }
    private void FrameTarget(int code)
    {
        TargetMask=Mask();
        if(Short){_phase=Phase.Leave;return;}
        switch(code)
        {
            case 1:Target=Step(Target,1);TargetMask=Mask();break;
            case 3:Target=Step(Target,-1);TargetMask=Mask();break;
            case 5:_phase=Phase.Leave;break;
            case 4:
                var caster=Character;var ether=Using;bool healed=false;
                // 801ddba8: every targeted slot below its maximum HP is healed; the cost is charged once if any was.
                for(int slot=0;slot<_party.Length;slot++)
                {
                    if((TargetMask&(1<<slot))==0)continue;
                    var target=_world!.Roster.Get(_party[slot]);
                    if(target.Hp==target.MaxHp)continue;
                    AbilityRules.Heal(caster,target,ether.Power);healed=true;
                }
                if(healed){caster.Ep=(caster.Ep-ether.Cost)&0xffff;Sound=AbilitiesScreenSound.Used;}
                else Sound=AbilitiesScreenSound.Buzz;
                break;
        }
    }
    public void Abandon() { _phase=Phase.Closed;_world=null; }
}

/// <summary>
/// The Status screen's Skills option (801e20c8): a member's thirteen deathblow rows, view only. The shoulder codes change
/// the member, passing over characters 7 and 8; Cancel leaves; nothing is written.
/// </summary>
public sealed class SkillsScreenState
{
    private readonly AbilityCatalog _catalog;
    private readonly int[] _party=new int[MainMenuState.PartySlots];
    private XenoWorld? _world;
    public SkillsScreenState(AbilityCatalog catalog) { _catalog=catalog; }
    public bool IsOpen => _world!=null;
    /// <summary>The party slot on show (s0).</summary>
    public int Member { get; private set; }
    public CharacterState Character => _world!.Roster.Get(_party[Member]);
    public DeathblowRow Row(int row) => AbilityRules.Row(_catalog,Character,row,_world!.AdvancedDeathblows);

    /// <summary>801e2100: characters 7 and 8 are refused with the buzz; the list does not open.</summary>
    public bool Open(MainMenuState menu,int member)
    {
        if(IsOpen || menu.Campaign is not { } world || (uint)member>=MainMenuState.PartySlots || menu.Party[member]<0 || AbilityRules.Listless(menu.Party[member]))return false;
        _world=world;menu.Party.CopyTo(_party);Member=member;return true;
    }
    /// <summary>801e219c / 801e21e0: 801d9704 again while it lands on character 7 or 8.</summary>
    private int Step(int slot,int direction)
    {
        do slot=(slot+direction+_party.Length)%_party.Length;while(_party[slot]<0 || AbilityRules.Listless(_party[slot]));
        return slot;
    }
    /// <summary>One original frame. Returns false once the list has been left.</summary>
    public bool Frame(int code)
    {
        if(!IsOpen)return false;
        switch(code)
        {
            case 9:Member=Step(Member,1);break;
            case 10:Member=Step(Member,-1);break;
            case 5:_world=null;return false;
        }
        return true;
    }
    public void Abandon() { _world=null; }
}
