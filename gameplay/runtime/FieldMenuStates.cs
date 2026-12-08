// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text.Json;
using Wol.Engine.Flow;

namespace Xeno;

public enum PartySide : byte { Party,Reserve }
public enum PartyOrganizationResult : byte { None,Picked,Swapped,Refused,Released,Leave }

/// <summary>
/// Menu request 1 (field fe 56 / fe cf, overlay 2598). The screen exchanges one party member with one reserve member
/// (801cab48); the roster itself moves once, when the screen closes (801c9748).
/// </summary>
public sealed class PartyOrganizationState
{
    public const int PartySlots=3,ReserveRows=6,Characters=11;
    private readonly int[] _party=new int[PartySlots],_reserve=new int[Characters];
    private readonly string[]? _names;
    /// <summary>The installed character names; a field without the screen's command carries none.</summary>
    public bool Installed => _names!=null;
    public PartyOrganizationState(string[]? names=null)
    {
        if(names!=null && names.Length!=Characters)throw new ArgumentException("Party organisation names the eleven original characters.");
        _names=names;
    }
    public string Name(int character) => Campaign!.Names.Resolve(character,_names![character]);
    /// <summary>Character ids by party slot; -1 is an empty slot.</summary>
    public ReadOnlySpan<int> Party => _party;
    /// <summary>Selectable characters outside the party in id order (801c9908); -1 pads the list.</summary>
    public ReadOnlySpan<int> Reserve => _reserve;
    public XenoWorld? Campaign { get; private set; }
    public PresentationReceipt? Receipt { get; private set; }
    public bool IsOpen => Receipt.HasValue;
    public PartySide Side { get; private set; }
    public int Row { get; private set; }
    public bool Picked { get; private set; }
    public PartySide PickedSide { get; private set; }
    public int PickedRow { get; private set; }
    public bool Changed { get; private set; }

    /// <summary>801c559c: a character is listed when recruited ([8005a39c]+0x1d30) and inside the party frame mask (+0x1d32).</summary>
    public static bool Selectable(XenoWorld world,CharacterState member) => member.Available && (world.PartyFrameMask&(1u<<member.Id))!=0;
    public bool Request(XenoWorld world,in PresentationReceipt receipt)
    {
        if(IsOpen || !Installed || !receipt.Awaited || world.Battle!=null)return false;
        int members=0;Array.Fill(_party,-1);Array.Fill(_reserve,-1);
        // 801c5670: a slot whose identity is not listed stays empty. The list mask (801c5618) keeps bits 0..10,
        // so the field guest's slot is one of them.
        for(int slot=0;slot<PartySlots;slot++)
            if(world.PartyRecord(slot) is { } listed && Selectable(world,listed)){_party[slot]=listed.Id;members++;}
        // The original leaves an unlisted member's slot empty and would save an empty party; the campaign requires a leader.
        if(members==0)return false;
        int row=0;
        for(int id=0;id<Characters;id++)
            if(world.Roster.TryGet(id,out var member) && Selectable(world,member) && Array.IndexOf(_party,id)<0)_reserve[row++]=id;
        Campaign=world;Receipt=receipt;Side=PartySide.Party;Row=0;Picked=false;Changed=false;return true;
    }
    /// <summary>
    /// 801caf30/801caf74: the party column wraps over its three slots; the reserve list stops at its six rows. A reserve longer
    /// than six never scrolls: Down at row 5 stays there (801caf60..801caf70: s1 clamped to 5, the first shown row s3 untouched),
    /// Up at row 0 lowers s3 and clamps it at 0 (801cafa8..801cafb8), and nothing in 801cad00..801cb0a8 raises s3, so the first
    /// shown row (work+1e14h's first, 801cadec) stays 0 and the members past the sixth are not reachable in this program.
    /// </summary>
    public void Move(int rows)
    {
        if(!IsOpen || rows is not (1 or -1))return;
        Row=Side==PartySide.Party?(Row+rows+PartySlots)%PartySlots:Math.Clamp(Row+rows,0,ReserveRows-1);
    }
    /// <summary>801cafcc/801caff4: the cursor changes column only while nothing is picked.</summary>
    public bool Select(PartySide side)
    {
        if(!IsOpen || Picked || Side==side)return false;
        Side=side;Row=0;return true;
    }
    public bool Locked(int character) => character<0 || Campaign==null || Campaign.Roster.Get(character).PartyLocked;
    /// <summary>801cae88: the first confirmation picks an entry and moves to the other column; the second exchanges the two.</summary>
    public PartyOrganizationResult Confirm()
    {
        if(!IsOpen)return PartyOrganizationResult.None;
        if(!Picked){Picked=true;PickedSide=Side;PickedRow=Row;Side=Side==PartySide.Party?PartySide.Reserve:PartySide.Party;Row=0;return PartyOrganizationResult.Picked;}
        int slot=Side==PartySide.Party?Row:PickedRow,reserve=Side==PartySide.Party?PickedRow:Row;
        // 801cab48: an empty entry or a locked character ([8005a39c]+0x2318) on either side refuses the exchange.
        if(Locked(_party[slot]) || Locked(_reserve[reserve]))return PartyOrganizationResult.Refused;
        (_party[slot],_reserve[reserve])=(_reserve[reserve],_party[slot]);Picked=false;Changed=true;return PartyOrganizationResult.Swapped;
    }
    /// <summary>801cae4c: cancel releases a picked entry, otherwise leaves the screen.</summary>
    public PartyOrganizationResult Back()
    {
        if(!IsOpen)return PartyOrganizationResult.None;
        if(!Picked)return PartyOrganizationResult.Leave;
        Picked=false;return PartyOrganizationResult.Released;
    }
    /// <summary>The close (the menu service's tail runs after the module): 801c9748 packs the slots toward the leader; the same
    /// character records move between the roster banks; the request ends.</summary>
    public bool Finish(in PresentationReceipt receipt)
    {
        if(!Commit(receipt))return false;
        Receipt=null;Campaign=null;Picked=false;return true;
    }
    private bool Commit(in PresentationReceipt receipt)
    {
        if(Receipt!=receipt || Campaign==null)return false;
        var world=Campaign;Span<int> order=stackalloc int[PartySlots];int count=0;
        foreach(int member in _party)if(member>=0)order[count++]=member;
        bool same=count==world.Roster.Active.Count;
        for(int slot=0;same && slot<count;slot++)same=world.Roster.Active[slot].Id==order[slot];
        if(!same)
        {
            Span<bool> stayed=stackalloc bool[Characters];foreach(var member in world.Roster.Active)stayed[member.Id]=true;
            world.Roster.SetActive(order[..count]);
            foreach(var member in world.Roster.Active)if(!stayed[member.Id])member.Mounted=false;
        }
        // 801cb038 stores the screen's three slots over the party bytes: the unlisted guest leaves the party.
        if(world.LeaveParty(XenoWorld.FieldGuest))same=false;
        Changed=!same;return true;
    }
    public bool Cancel(in PresentationReceipt receipt)
    {
        if(Receipt!=receipt)return false;Receipt=null;Campaign=null;Picked=false;return true;
    }
}

public readonly record struct NameEntryTarget(int Index,int[] Slots,int MaxLength,string Default);
public enum NameEntryResult : byte { None,Typed,Erased,Full,Invalid,Empty,Entered }

/// <summary>
/// Menu request 3 (field fe 58, overlay 2600). The entry starts from the slot's current name, accepts up to nine glyphs
/// for a character or ten for a Gear (801c55b8/801c55e4) and cannot end empty (801cb92c).
/// </summary>
public sealed class NameEntryState
{
    private readonly string[] _installed;
    private readonly NameEntryTarget[] _targets;
    private readonly char[] _text=new char[10];
    public ReadOnlySpan<NameEntryTarget> Targets => _targets;
    public NameEntryTarget Target { get; private set; }
    public XenoWorld? Campaign { get; private set; }
    public PresentationReceipt? Receipt { get; private set; }
    public bool IsOpen => Receipt.HasValue;
    public int Length { get; private set; }
    public ReadOnlySpan<char> Text => _text.AsSpan(0,Length);
    /// <summary>The character the exit strips from the end of the name (801cbbc8; see <c>MenuTables.NameEntryTrailing</c>).</summary>
    public char Trailing { get; }
    public NameEntryState(JsonElement source)
    {
        Trailing=source.GetProperty("Trailing").GetString() is [var trailing]?trailing:throw new ArgumentException("The name entry names one trailing character.");
        _installed=source.GetProperty("Names").Deserialize<string[]>()!;
        if(_installed.Length!=NameTable.Slots)throw new ArgumentException("The original name table has 31 slots.");
        _targets=source.GetProperty("Entries").Deserialize<NameEntryTarget[]>()!;
        foreach(var target in _targets)
        {
            if((uint)target.Index>=NameTable.Slots || target.Slots is not { Length:>=1 and <=3 } || target.MaxLength!=(target.Index<11?9:10) || target.Default!=_installed[target.Index] || target.Default.Length is <1 or >10)throw new ArgumentException("Invalid original name-entry target.");
            foreach(int slot in target.Slots)if((uint)slot>=NameTable.Slots)throw new ArgumentException("Invalid original name slot.");
        }
    }
    public bool Installed(int index)
    {
        foreach(var target in _targets)if(target.Index==index)return true;
        return false;
    }
    public string Name(XenoWorld world,int slot) => world.Names.Resolve(slot,_installed[slot]);
    public bool Request(XenoWorld world,in PresentationReceipt receipt,int index)
    {
        if(IsOpen || !receipt.Awaited || world.Battle!=null)return false;
        int entry=0;while(entry<_targets.Length && _targets[entry].Index!=index)entry++;if(entry==_targets.Length)return false;
        Target=_targets[entry];string current=Name(world,index);Length=Math.Min(current.Length,_text.Length);current.CopyTo(0,_text,0,Length);
        Campaign=world;Receipt=receipt;return true;
    }
    /// <summary>The original grid (801cbec0) offers capitals, small letters and digits; a blank is its erased cell.</summary>
    public static bool Glyph(char value) => value is >='A' and <='Z' or >='a' and <='z' or >='0' and <='9' or ' ';
    public NameEntryResult Type(char value)
    {
        if(!IsOpen)return NameEntryResult.None;
        if(!Glyph(value))return NameEntryResult.Invalid;
        if(Length>=Target.MaxLength)return NameEntryResult.Full;
        _text[Length++]=value;return NameEntryResult.Typed;
    }
    public NameEntryResult Erase()
    {
        if(!IsOpen || Length==0)return NameEntryResult.None;
        Length--;return NameEntryResult.Erased;
    }
    public NameEntryResult Reset()
    {
        if(!IsOpen)return NameEntryResult.None;
        Length=Target.Default.Length;Target.Default.CopyTo(0,_text,0,Length);return NameEntryResult.Typed;
    }
    /// <summary>801cb92c refuses a name whose first cell is blank; 801cbbc8 drops the trailing <see cref="Trailing"/>
    /// characters and every slot the target lists receives the name.</summary>
    public NameEntryResult Enter()
    {
        if(!IsOpen || Campaign==null)return NameEntryResult.None;
        if(Length==0 || _text[0]==' ')return NameEntryResult.Empty;
        // The last kept index starts at 0, so the first character always stays.
        int length=Length;while(length>1 && _text[length-1]==Trailing)length--;
        string name=new(_text,0,length);
        foreach(int slot in Target.Slots)Campaign.Names.Enter(slot,name);
        Length=length;return NameEntryResult.Entered;
    }
    public bool Cancel(in PresentationReceipt receipt)
    {
        if(Receipt!=receipt)return false;Receipt=null;Campaign=null;return true;
    }
    /// <summary>The close: the name is already entered (<see cref="Enter"/>); the request ends.</summary>
    public bool Finish(in PresentationReceipt receipt) => Cancel(receipt);
}
