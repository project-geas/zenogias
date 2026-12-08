// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno;

/// <summary>The Status entry's three options by cursor (label row 6 of 801ea1ec: glyphs 308, 307, 306).</summary>
public enum StatusOption : byte { Equip,Abilities,Skills }
public enum StatusScreenResult : byte { None,Moved,Member,Entered,Refused,Closed }

/// <summary>
/// The Status entry (801e2be4). It starts on the first listed party slot with the cursor on Skills. Showing a member
/// rebuilds that record's equipment-derived fields (801e36d4) before the displayed values are formed (801e3a80), so the
/// screen writes the roster record exactly as the original writes the save block.
/// </summary>
public sealed class StatusScreenState
{
    public const int Options=3;
    private readonly CharacterEquipmentCatalog _equipment;
    private readonly int[] _party=new int[MainMenuState.PartySlots];
    private XenoWorld? _world;
    private int _shown;
    public StatusScreenState(CharacterEquipmentCatalog equipment) { _equipment=equipment; }
    public bool IsOpen => _world!=null;
    /// <summary>The party slot on show (register s1).</summary>
    public int Member { get; private set; }
    /// <summary>work+0x338.</summary>
    public int Cursor { get; private set; }
    public StatusOption Option => (StatusOption)Cursor;
    public CharacterState Character => _world!.Roster.Get(_party[Member]);
    public CharacterDisplayStats Shown { get; private set; }
    /// <summary>How often a member was put on show, each a recalculation of its record.</summary>
    public int Recalculations { get; private set; }

    public bool Open(MainMenuState menu)
    {
        if(IsOpen || menu.Campaign is not { } world)return false;
        menu.Party.CopyTo(_party);
        // 801e2c34: the first listed slot, whatever the main menu's member is.
        int first=0;while(first<_party.Length && _party[first]<0)first++;
        if(first==_party.Length)return false;
        _world=world;Member=first;Cursor=(int)StatusOption.Skills;_shown=-1;Show();return true;
    }
    /// <summary>801e2c94: a member newly on show is recalculated, then displayed.</summary>
    private void Show()
    {
        if(_shown==Member)return;
        _equipment.Recalculate(Character);Shown=CharacterEquipmentCatalog.Display(Character,_equipment.Program);_shown=Member;Recalculations++;
    }
    /// <summary>801d9704 with its third argument clear: the next or previous listed slot, wrapping.</summary>
    private int Step(int slot,int direction) => MainMenuState.StepParty(_party,slot,direction);
    /// <summary>One input code of the loop at 801e2c88 (jump table 801c51b4).</summary>
    public StatusScreenResult Press(int code)
    {
        if(!IsOpen)return StatusScreenResult.None;
        switch(code)
        {
            case 1:Cursor=Cursor==0?Options-1:Cursor-1;return StatusScreenResult.Moved;
            case 3:Cursor=Cursor+1<Options?Cursor+1:0;return StatusScreenResult.Moved;
            case 9:Member=Step(Member,1);Show();return StatusScreenResult.Member;
            case 10:Member=Step(Member,-1);Show();return StatusScreenResult.Member;
            case 5:_world=null;return StatusScreenResult.Closed;
            case 4:
                // 801e2100: the deathblow list buzzes for characters 7 and 8.
                if(Option==StatusOption.Skills && Character.Id is 7 or 8)return StatusScreenResult.Refused;
                return StatusScreenResult.Entered;
            default:return StatusScreenResult.None;
        }
    }
    /// <summary>801e2e5c..: returning from an option forces the member to be recalculated and shown again.</summary>
    public void Returned() { _shown=-1;Show(); }
    public void Abandon() { _world=null; }
}
