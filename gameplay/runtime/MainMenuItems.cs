// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text.Json;

namespace Xeno;

/// <summary>The fields of one original item record the field menu reads (+6, +4 bit 0, +8, +0xa, +0xc).</summary>
public readonly record struct FieldItem(string Name,string Description,int Availability,bool Party,int Factor,int Flags,int Mask)
{
    /// <summary>801e3510: the two debug items (factor 1 fills the inventory banks, 2 rewrites the ability records).</summary>
    public bool Debug => (Flags&1)!=0 && Factor is 1 or 2;
}

public static class FieldItemRules
{
    public const int Items=150;
    public static FieldItem[] Load(JsonElement source)
    {
        if(source.GetArrayLength()!=Items)throw new ArgumentException("The original item table has 150 records.");
        var items=new FieldItem[Items];int index=0;
        foreach(var item in source.EnumerateArray())
            items[index++]=new(item.GetProperty("Name").GetString()!,item.GetProperty("Description").GetString()!,item.GetProperty("Availability").GetInt32(),item.GetProperty("Party").GetBoolean(),item.GetProperty("Factor").GetInt32(),item.GetProperty("Flags").GetInt32(),item.GetProperty("Mask").GetInt32());
        return items;
    }
    /// <summary>801db984: record byte 6 bit 0x80 allows field use; bit 0x20 also needs the menu parameter (80059171, the fe 99 word).</summary>
    public static bool Usable(in FieldItem item,int requestMode) => (item.Availability&0x80)!=0 && ((item.Availability&0x20)==0 || requestMode!=0);

    /// <summary>801e31c0 with the world: the record rules, then the debug routines of 801e3510 for record +0xa bit 0.</summary>
    public static bool Apply(XenoWorld world,CharacterState member,in FieldItem item,Xeno.Disc.MenuProgramVariants? program=null)
    {
        bool refused=Apply(member,item,program);
        if((item.Flags&1)!=0)
            switch(item.Factor)
            {
                case 1:FieldDebugItems.Fill(world.Inventory);break;
                case 2:FieldDebugItems.Learn(world);break;
            }
        return refused;
    }

    /// <summary>801e31c0: apply one item to one character record. Returns whether the character refused it.</summary>
    public static bool Apply(CharacterState member,in FieldItem item,Xeno.Disc.MenuProgramVariants? program=null)
    {
        bool hpFull=false,epFull=false;int flags=item.Flags,factor=item.Factor,mask=item.Mask;
        if((flags&0x8000)!=0){if(member.Hp==member.MaxHp)hpFull=true;else member.Hp=(member.Hp+factor*50)&0xffff;}
        if((flags&0x4000)!=0){if(member.Ep==member.MaxEp)epFull=true;else member.Ep=(member.Ep+factor*10)&0xffff;}
        // 801e32a8 clamps both resources for every item.
        if(member.Hp>member.MaxHp)member.Hp=member.MaxHp;
        if(member.Ep>member.MaxEp)member.Ep=member.MaxEp;
        if((flags&4)!=0 && program is { DriveCaps:true })
        {
            // The rebalanced 801e3304: each sum (not wrapped) is capped as it is stored, and the EP sum keeps its value below
            // 201 before 801e346c caps it at 99 as retail does.
            static int Capped(int sum,int limit,int cap)=>sum<limit?sum:cap;
            if((mask&0x8000)!=0)member.Attack=Capped(member.Attack+factor,201,200);
            if((mask&0x4000)!=0)member.Defence=Capped(member.Defence+factor,201,200);
            if((mask&0x2000)!=0)member.Ether=Capped(member.Ether+factor,201,200);
            if((mask&0x1000)!=0)member.EtherDefence=Capped(member.EtherDefence+factor,201,200);
            if((mask&0x800)!=0)member.MaxHp=Capped((int)member.MaxHp+factor,1000,999);
            if((mask&0x400)!=0)member.MaxEp=Capped((int)member.MaxEp+factor,201,99);
            if((mask&0x200)!=0)member.Agility=Capped(member.Agility+factor,17,16);
            if((mask&0x100)!=0)member.LearningRate=Capped(member.LearningRate+factor,13,12);
            member.MaxEp=Math.Min(member.MaxEp,99);
        }
        else if((flags&4)!=0)
        {
            if((mask&0x8000)!=0)member.Attack=(member.Attack+factor)&0xff;
            if((mask&0x4000)!=0)member.Defence=(member.Defence+factor)&0xff;
            if((mask&0x2000)!=0)member.Ether=(member.Ether+factor)&0xff;
            if((mask&0x1000)!=0)member.EtherDefence=(member.EtherDefence+factor)&0xff;
            if((mask&0x800)!=0)member.MaxHp=(member.MaxHp+factor)&0xffff;
            if((mask&0x400)!=0)member.MaxEp=(member.MaxEp+factor)&0xffff;
            member.Attack=Math.Min(member.Attack,200);member.Defence=Math.Min(member.Defence,200);member.Ether=Math.Min(member.Ether,200);member.EtherDefence=Math.Min(member.EtherDefence,200);
            member.MaxHp=Math.Min(member.MaxHp,999);member.MaxEp=Math.Min(member.MaxEp,99);
        }
        if((flags&2)!=0)
        {
            int amount=mask&0xff;
            member.WeightExtra=(mask&0x8000)!=0?Math.Min((member.WeightExtra+amount)&0xff,200):member.WeightExtra<amount?0:member.WeightExtra-amount;
        }
        return (flags&0xc000) switch { 0xc000=>hpFull && epFull,0x8000=>hpFull,0x4000=>epFull,_=>false };
    }
}

public enum ItemsScreenSound : byte { None,Used,Buzz }

/// <summary>
/// The Items entry (801dbe54): the raw 150 slots of inventory bank 0 in a 2x8 window. Confirm marks a cell; confirming it
/// again uses the item (801db920), confirming another cell swaps the two slots (801dbd4c). One <see cref="Frame"/> is one
/// original frame with its input code (8 for none).
/// </summary>
public sealed class ItemsScreenState
{
    public const int Bank=0,Visible=16,NoMark=0xff,NoInput=8;
    private enum Phase : byte { Closed,List,Target,Leave }
    private Phase _phase;
    private readonly FieldItem[] _items;
    private readonly int[] _party=new int[MainMenuState.PartySlots];
    private XenoWorld? _world;
    private int _drawn,_index,_result,_requestMode,_start;
    private bool _redraw;
    private FieldItem _item;
    private readonly Xeno.Disc.MenuProgramVariants _program;
    public ItemsScreenState(FieldItem[] items,Xeno.Disc.MenuProgramVariants? program=null) { _items=items;_program=program??Xeno.Disc.MenuProgramVariants.Retail; }
    public bool IsOpen => _phase!=Phase.Closed;
    public bool Targeting => _phase==Phase.Target;
    public bool Listing => _phase==Phase.List;
    public FieldItem Using => _item;
    /// <summary>The use window is closing: the original spends frames whose input is dropped.</summary>
    public bool Settling => _phase==Phase.Leave || _phase==Phase.Target && Stack(_index).Quantity==0;
    public int Cursor { get; private set; }
    public int Scroll { get; private set; }
    public int Limit { get; private set; }
    public int Mark { get; private set; } = NoMark;
    /// <summary>The party slot the next use applies to; whole-party items apply to every listed slot.</summary>
    public int Member { get; private set; }
    public int TargetMask { get; private set; }
    public ItemsScreenSound Sound { get; private set; }
    public int Index => Scroll*2+Cursor;
    public ref ItemStack Stack(int index) => ref _world!.Inventory.Categories[Bank][index];
    public FieldItem Item(int index) => _items[Stack(index).Item];
    public bool Usable(int index) => Stack(index).Item!=0 && FieldItemRules.Usable(Item(index),_requestMode);

    /// <summary>801da4a8 / 801dbdb4: the scroll limit comes once from the last occupied slot.</summary>
    public bool Open(MainMenuState menu)
    {
        if(IsOpen || menu.Campaign is not { } world || world.Inventory.Categories.Length<=Bank || world.Inventory.Categories[Bank].Length!=FieldItemRules.Items)return false;
        _world=world;menu.Party.CopyTo(_party);Member=_start=menu.Member;_requestMode=menu.RequestMode;
        int last=-1;var bank=world.Inventory.Categories[Bank];
        for(int slot=0;slot<bank.Length;slot++)if(bank[slot].Item!=0)last=slot;
        // The original leaves the limit of a completely empty bank to an unset register; an empty list does not scroll here.
        Limit=last<Visible?0:(last-Visible)/2+1;
        Cursor=Scroll=0;Mark=NoMark;_drawn=NoMark;_phase=Phase.List;Sound=ItemsScreenSound.None;return true;
    }
    /// <summary>801da5bc: drawing the window normalises its sixteen slots.</summary>
    private void Normalise()
    {
        var bank=_world!.Inventory.Categories[Bank];
        for(int slot=Scroll*2;slot<Scroll*2+Visible && slot<bank.Length;slot++)
        {
            if(bank[slot].Item==0)bank[slot].Quantity=0;
            else if(bank[slot].Quantity==0)bank[slot].Item=0;
            else if(bank[slot].Quantity>99)bank[slot].Quantity=99;
        }
    }
    /// <summary>801d9704: the next or previous listed party slot, wrapping.</summary>
    private int Step(int slot,int direction)
    {
        do slot=(slot+direction+MainMenuState.PartySlots)%MainMenuState.PartySlots;while(_party[slot]<0);
        return slot;
    }
    /// <summary>One original frame. Returns false once the screen has been left.</summary>
    public bool Frame(int code)
    {
        Sound=ItemsScreenSound.None;
        switch(_phase)
        {
            case Phase.Closed:return false;
            case Phase.Leave:
                // 801dbcd4: the closing frame's input is dropped; a use that emptied its stack redraws the list.
                if(_result!=0)_drawn=NoMark;
                Mark=NoMark;_phase=Phase.List;return true;
            case Phase.Target:FrameTarget(code);return true;
        }
        if(Scroll!=_drawn){Normalise();_drawn=Scroll;}
        switch(code)
        {
            case 0:if(Cursor+1<Visible)Cursor++;else if(Scroll+1<=Limit){Scroll++;Cursor=14;}break;
            case 1:if(Cursor+2<Visible)Cursor+=2;else if(Scroll+1<=Limit)Scroll++;break;
            case 2:if(Cursor-1>=0)Cursor--;else if(Scroll-1>=0){Scroll--;Cursor=1;}break;
            case 3:if(Cursor-2>=0)Cursor-=2;else if(Scroll-1>=0)Scroll--;break;
            case 9:Scroll=Math.Min(Scroll+8,Limit);break;
            case 10:Scroll=Math.Max(Scroll-8,0);break;
            case 4:
                if(Mark==NoMark)Mark=Index;
                else if(Mark==Index)
                {
                    // 801db9dc: an empty or unusable cell returns at once, silently.
                    if(!Usable(Index)){Mark=NoMark;break;}
                    // 801db920 starts every use on the menu's member (work+0x4dc); its own choice is not kept.
                    _index=Index;_item=Item(Index);_redraw=true;_phase=Phase.Target;Member=_start;TargetMask=Mask();
                }
                else
                {
                    (Stack(Index),Stack(Mark))=(Stack(Mark),Stack(Index));
                    _drawn=NoMark;Mark=NoMark;
                }
                break;
            case 5:
                if(Mark==NoMark){_phase=Phase.Closed;_world=null;return false;}
                Mark=NoMark;break;
        }
        return true;
    }
    private int Mask()
    {
        if(!_item.Party)return 1<<Member;
        int mask=0;for(int slot=0;slot<_party.Length;slot++)if(_party[slot]>=0)mask|=1<<slot;
        return mask;
    }
    private void FrameTarget(int code)
    {
        if(_redraw){Normalise();_redraw=false;}
        ref var stack=ref Stack(_index);
        TargetMask=Mask();
        // 801dbb6c: an emptied stack closes the window and reports its targets, so the list is redrawn.
        if(stack.Quantity==0){_result=TargetMask;_phase=Phase.Leave;return;}
        switch(code)
        {
            case 1:Member=Step(Member,1);TargetMask=Mask();break;
            case 3:Member=Step(Member,-1);TargetMask=Mask();break;
            case 5:_result=0;_phase=Phase.Leave;break;
            case 4:
                // 801dbbd8: each confirm applies the item the slot holds now; the target mode stays the first item's (sp+0x38).
                var item=Item(_index);bool used=false;
                // 801dbba4: every targeted member is offered the item; one unit is spent if any accepted.
                for(int slot=0;slot<_party.Length;slot++)
                    if((TargetMask&(1<<slot))!=0)used|=!FieldItemRules.Apply(_world!,_world!.Roster.Get(_party[slot]),item,_program);
                if(used)
                {
                    Sound=ItemsScreenSound.Used;
                    if(--stack.Quantity==0)stack.Item=0;
                }
                else Sound=ItemsScreenSound.Buzz;
                _redraw=true;break;
        }
    }
    public void Abandon() { _phase=Phase.Closed;_world=null; }
}
