// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno;

/// <summary>
/// The Gear entry's Abilities (801ddf24 mode 1) and Gear Option (mode 2) lists. Mode 1 lists the Gear ethers of ability
/// record +6 and never enables a cell. Mode 2 lists one option per bit of record +0x1a in the even cells; only cell 0, Fix
/// Frame HP, can be used, when the Gear's fuel covers the fuel the block loader computed (801e4998). Using it repairs the
/// caster's own Gear by a tenth of its maximum HP and charges the fuel once per confirm (801dd790, 801e35bc). The member
/// switch passes over slots without a Gear. One <see cref="Frame"/> is one original frame with its input code.
/// </summary>
public sealed class GearAbilitiesScreenState
{
    public const int NoInput=8,Columns=2;
    private enum Phase : byte { Closed,List,Target,Leave }
    private Phase _phase;
    private readonly GearMenuCatalog _catalog;
    private readonly int[] _party=new int[MainMenuState.PartySlots];
    private readonly bool[] _gear=new bool[MainMenuState.PartySlots];
    private readonly int[] _fuel=new int[MainMenuState.PartySlots];
    private XenoWorld? _world;
    public GearAbilitiesScreenState(GearMenuCatalog catalog,int mode)
    {
        if(mode is not (1 or 2))throw new ArgumentOutOfRangeException(nameof(mode),"The Gear lists are modes 1 and 2 of 801ddf24.");
        _catalog=catalog;Mode=mode;
    }
    /// <summary>1 Gear ethers, 2 Gear options.</summary>
    public int Mode { get; }
    public bool IsOpen => _phase!=Phase.Closed;
    public bool Listing => _phase==Phase.List;
    public bool Targeting => _phase==Phase.Target;
    public bool Settling => _phase==Phase.Leave || _phase==Phase.Target && Short;
    public int Member { get; private set; }
    public int Cursor { get; private set; }
    public int TargetMask { get; private set; }
    public AbilitiesScreenSound Sound { get; private set; }
    public CharacterState Character => _world!.Roster.Get(_party[Member]);
    public GearState Gear => Character.Gear;
    /// <summary>The cell's entry: mode 1 Gear ether cell, mode 2 option cell/2 (odd cells are empty).</summary>
    /// <remarks>Cells 8 and 10 of mode 2 (bits 0x0800 and 0x0400 of +0x1a) read past the block's four option rows: the original
    /// names them from the next Gear's rows and takes the fuel from whatever follows the block, so they are not converted.</remarks>
    public GearAbility Entry(int cell) => Mode==1?_catalog.Ethers[Gear.Id][cell]:(cell&1)!=0?default:cell/2<GearMenuCatalog.OptionRows?_catalog.Rows[Gear.Id][cell/2]:new("(not converted)","",-1,false);
    /// <summary>The cost shown: mode 1 EP (+0x13), mode 2 fuel (+0x24 as the loader left it); -1 where it is not converted.</summary>
    public int Cost(int cell) => Mode==1?Entry(cell).Cost:(cell&1)==0?(cell==0?_fuel[Member]:Entry(cell).Cost):0;
    /// <summary>801dc3d8 modes 1 and 2.</summary>
    public int Flag(int cell)
    {
        var member=Character;
        if(Mode==1)return AbilityRules.Learned(member.Abilities3,cell)?AbilityRules.Shown:0;
        if((cell&1)!=0 || !AbilityRules.Learned(member.GearCommandFlags,cell/2))return 0;
        return cell==0 && Gear.Fuel>=_fuel[Member]?AbilityRules.Shown|AbilityRules.Enabled:AbilityRules.Shown;
    }
    /// <summary>801dd8f0 in mode 2: the Gear's fuel no longer covers the option, which ends the use window.</summary>
    private bool Short => Gear.Fuel-Cost(Cursor)<0;

    public bool Open(MainMenuState menu,int member)
    {
        if(IsOpen || menu.Campaign is not { } world || (uint)member>=MainMenuState.PartySlots || !menu.HasGear[member])return false;
        menu.Party.CopyTo(_party);menu.HasGear.CopyTo(_gear);
        // 801dc1d4 -> 801c72bc(5 or 6): every listed Gear's block is loaded once, and 801e4998 sets Fix Frame HP's fuel from its maximum HP.
        for(int slot=0;slot<_party.Length;slot++)
        {
            if(!_gear[slot])continue;
            var gear=world.Roster.Get(_party[slot]).Gear;
            if(!GearScreenState.Convertible(gear.Id))return false;
            _fuel[slot]=GearMenuCatalog.RepairFuel(gear.MaxHp);
        }
        _world=world;Member=member;Cursor=0;TargetMask=0;_phase=Phase.List;Sound=AbilitiesScreenSound.None;return true;
    }
    private int Step(int slot,int direction) => MainMenuState.StepGear(_gear,slot,direction);
    public bool Frame(int code)
    {
        Sound=AbilitiesScreenSound.None;
        switch(_phase)
        {
            case Phase.Closed:return false;
            case Phase.Leave:_phase=Phase.List;return true;
            case Phase.Target:FrameTarget(code);return true;
        }
        switch(code)
        {
            // 801de1a0 / 801de1c8: mode 2 ignores Right and Left.
            case 0:if(Mode!=2)Cursor=Math.Min(Cursor+1,AbilityCatalog.Cells-1);break;
            case 2:if(Mode!=2)Cursor=Math.Max(Cursor-1,0);break;
            case 1:if(Cursor+Columns<AbilityCatalog.Cells)Cursor+=Columns;break;
            case 3:if(Cursor-Columns>=0)Cursor-=Columns;break;
            case 9:Member=Step(Member,1);break;
            case 10:Member=Step(Member,-1);break;
            case 5:_phase=Phase.Closed;_world=null;return false;
            case 4:
                if((Flag(Cursor)&AbilityRules.Enabled)==0)break;
                TargetMask=Mask();_phase=Phase.Target;break;
        }
        return true;
    }
    /// <summary>801dd790 mode 2: the target is the list's slot, or every slot for a row with flag bit 0.</summary>
    private int Mask()
    {
        if(!Entry(Cursor).Party)return 1<<Member;
        int mask=0;for(int slot=0;slot<_party.Length;slot++)if(_party[slot]>=0)mask|=1<<slot;
        return mask;
    }
    private void FrameTarget(int code)
    {
        TargetMask=Mask();
        if(Short){_phase=Phase.Leave;return;}
        switch(code)
        {
            case 5:_phase=Phase.Leave;break;
            case 4:
                // 801ddc2c: a targeted slot counts while its Gear's HP differs from the maximum HP of slot (cursor)'s Gear;
                // each count repairs the caster's own Gear (801e35bc mode 2).
                var caster=Gear;var measure=_world!.Roster.Get(_party[Cursor]).Gear;bool repaired=false;
                for(int slot=0;slot<_party.Length;slot++)
                {
                    if((TargetMask&(1<<slot))==0)continue;
                    var target=_world.Roster.Get(_party[slot]).Gear;
                    if(target.Hp==measure.MaxHp)continue;
                    long sum=(caster.Hp+caster.MaxHp/10)&0xffffffff;caster.Hp=caster.MaxHp<sum?caster.MaxHp:sum;repaired=true;
                }
                if(repaired){caster.Fuel=(caster.Fuel-Cost(Cursor))&0xffff;Sound=AbilitiesScreenSound.Used;}
                else Sound=AbilitiesScreenSound.Buzz;
                break;
        }
    }
    public void Abandon() { _phase=Phase.Closed;_world=null; }
}
