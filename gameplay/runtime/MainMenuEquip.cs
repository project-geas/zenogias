// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno;

/// <summary>
/// 801df5d0: the equipment bytes of one record as they were when the list was opened (+0x6a..0x76 of the fifteen copied;
/// +0x73 is restored but never edited and +0x77/+0x78 are copied but never restored), and the displayed values of that
/// moment (the copy of T+0xb8 the list compares against).
/// </summary>
public sealed class EquipSnapshot
{
    public int Weapon;
    public int[] Guns { get; } = new int[4];
    public int[] Ammunition { get; } = new int[4];
    public int[] Accessories { get; } = new int[3];
    public CharacterDisplayStats Shown;
    public void Take(CharacterState member,CharacterDisplayStats shown)
    {
        Weapon=member.WeaponId;member.ExtraGuns.CopyTo(Guns,0);member.Ammunition.CopyTo(Ammunition,0);member.Accessories.CopyTo(Accessories,0);Shown=shown;
    }
    /// <summary>801df890: the weapon, guns, ammunition rows and accessories go back; nothing else.</summary>
    public void Restore(CharacterState member)
    {
        member.WeaponId=Weapon;Guns.CopyTo(member.ExtraGuns,0);Ammunition.CopyTo(member.Ammunition,0);Accessories.CopyTo(member.Accessories,0);
    }
    /// <summary>The snapshot byte of a row: page 1 is +0x6f+row, page 0 the weapon or +0x73+row.</summary>
    public int Field(int row,int page) => page!=0?Ammunition[row]:row==0?Weapon:Accessories[row-1];
    /// <summary>801de640: ammunition row k is paired with the gun in +0x6a+k.</summary>
    public int Gun(int row) => row==0?Weapon:Guns[row-1];
}

/// <summary>The rules of the character Equip screen (801e05d0 with its third argument clear) outside its cursor loop.</summary>
public static class CharacterEquipRules
{
    public const int WeaponBank=1,AccessoryBank=2,Rows=4,Visible=8,Gunner=4;
    /// <summary>The original arrays hold 200 entries (801ea730, 801ea7f8); a full accessory bank plus the blank row would be one more.</summary>
    public const int Listed=201;

    /// <summary>801dfb68 / 801df0d4: the record byte a row edits.</summary>
    public static ref int Field(CharacterState member,int row,int page)
    {
        if(page!=0)return ref member.Ammunition[row];
        if(row==0)return ref member.WeaponId;
        return ref member.Accessories[row-1];
    }

    /// <summary>
    /// 801de5cc: the candidates of a row in bank-slot order, with their stack quantities. Weapons (801de970): the wearer
    /// bit, a class below 5 and an id below 50. Ammunition (801de9d8): the wearer bit, the class of the paired gun and an
    /// id from 50. Accessories (801dea48): a leading blank row, then the wearer bit and an exclusive group that is clear,
    /// shared with the item this row held, or not worn in any of the three rows. Returns the count.
    /// </summary>
    public static int Candidates(CharacterEquipmentCatalog catalog,ItemStack[] bank,int character,int row,int page,EquipSnapshot snapshot,int[] ids,int[] quantities)
    {
        Array.Clear(ids);Array.Clear(quantities);int bit=1<<character,count=0;
        if(page!=0 || row==0)
        {
            var weapons=catalog.Weapons;int paired=page!=0?weapons[snapshot.Gun(row)].Class:0;
            foreach(var stack in bank)
            {
                // An id past the table reads foreign memory in the original; no stack can hold one here.
                if((uint)stack.Item>=(uint)weapons.Length)continue;
                var weapon=weapons[stack.Item];
                if((weapon.Mask&bit)==0 || (page!=0?weapon.Class!=paired || stack.Item<XenoWorld.FirstAmmunition:weapon.Class>=5 || stack.Item>=XenoWorld.FirstAmmunition))continue;
                ids[count]=stack.Item;quantities[count++]=stack.Quantity;
            }
            return count;
        }
        var accessories=catalog.Accessories;int own=accessories[snapshot.Accessories[row-1]].Group,worn=0;
        foreach(int accessory in snapshot.Accessories)worn|=accessories[accessory].Group;
        // 801de828: entry 0 stays the blank row that removes the accessory.
        count=1;
        foreach(var stack in bank)
        {
            if((uint)stack.Item>=(uint)accessories.Length)continue;
            var accessory=accessories[stack.Item];
            if((accessory.Mask&bit)==0 || accessory.Group!=0 && (own&accessory.Group)==0 && (worn&accessory.Group)!=0)continue;
            ids[count]=stack.Item;quantities[count++]=stack.Quantity;
        }
        return count;
    }

    /// <summary>
    /// 801df4c0: one unit of the taken id leaves its first stack, the returned id joins its first stack or else the first
    /// empty slot, then every slot is swept (an empty stack frees its slot, a quantity from 100 becomes 99). As in the
    /// original, an item returned to a stack of 99 or to a bank without an empty slot is lost.
    /// </summary>
    public static void Exchange(ItemStack[] bank,int taken,int returned)
    {
        if(taken!=0)
            for(int slot=0;slot<bank.Length;slot++)
                if(bank[slot].Item==taken){bank[slot].Quantity=(bank[slot].Quantity-1)&0xff;break;}
        if(returned!=0)
        {
            int slot=0;
            while(slot<bank.Length && bank[slot].Item!=returned)slot++;
            if(slot<bank.Length)bank[slot].Quantity=(bank[slot].Quantity+1)&0xff;
            else
                for(slot=0;slot<bank.Length;slot++)
                    if(bank[slot].Item==0){bank[slot]=new() {Item=returned,Quantity=1};break;}
        }
        for(int slot=0;slot<bank.Length;slot++)
        {
            if(bank[slot].Quantity==0)bank[slot].Item=0;
            else if(bank[slot].Quantity>=100)bank[slot].Quantity=99;
        }
    }

    /// <summary>
    /// 801df0d4: commit the previewed id of a row against the snapshot. A blank weapon or ammunition row puts the old id
    /// back and changes nothing. Loading ammunition whose counter (save block +0x2286+id) is below 100 drops the old
    /// ammunition instead of returning it, and the counter becomes 100. Returns true only for a new weapon on character 4
    /// (801df2f0), which makes the loop unload the first ammunition row.
    /// </summary>
    public static bool Confirm(XenoWorld world,CharacterState member,int row,int page,EquipSnapshot snapshot)
    {
        ref int field=ref Field(member,row,page);int taken=field,returned=snapshot.Field(row,page);
        if(page!=0)
        {
            if(taken==0){field=returned;return false;}
            ref int counter=ref world.AmmunitionCounters[taken-XenoWorld.FirstAmmunition];
            if(counter<100)returned=0;
            counter=100;Exchange(world.Inventory.Categories[WeaponBank],taken,returned);return false;
        }
        if(row==0)
        {
            if(taken==0){field=returned;return false;}
            Exchange(world.Inventory.Categories[WeaponBank],taken,returned);return member.Id==Gunner;
        }
        Exchange(world.Inventory.Categories[AccessoryBank],taken,returned);return false;
    }

    /// <summary>
    /// 801e0434: the first ammunition row is emptied; every stack of that id gains one unit up to 99, or the first empty
    /// slot receives it. With the row already empty the original matches id 0, so every empty slot ends with quantity 1.
    /// </summary>
    public static void Unload(ItemStack[] bank,CharacterState member) => UnloadItem(bank,ref member.Ammunition[0]);

    internal static void UnloadItem(ItemStack[] bank,ref int field)
    {
        int id=field;bool found=false;field=0;
        for(int slot=0;slot<bank.Length;slot++)
            if(bank[slot].Item==id){found=true;if(++bank[slot].Quantity>99)bank[slot].Quantity=99;}
        if(found)return;
        for(int slot=0;slot<bank.Length;slot++)
            if(bank[slot].Item==0){bank[slot]=new() {Item=id,Quantity=1};return;}
    }
}

/// <summary>
/// The Equip entry (801e0f78 -> 801e05d0, character mode). Four rows: the weapon and three accessories; character 4 has a
/// second page of four ammunition rows. Opening a row lists its candidates; moving over them writes the hovered id into
/// the live record and recalculates it (801dfb68, 801e36d4), confirm exchanges with the inventory, cancel restores the
/// snapshot. One <see cref="Frame"/> is one original frame with its input code (8 for none). The record and the banks are
/// edited in place; this state holds cursors, the snapshot and the candidate list.
/// </summary>
public sealed class EquipScreenState
{
    public const int NoInput=8;
    private const int None=0xff;
    private readonly CharacterEquipmentCatalog _equipment;
    private readonly int[] _party=new int[MainMenuState.PartySlots],_ids=new int[CharacterEquipRules.Listed],_quantities=new int[CharacterEquipRules.Listed];
    private readonly EquipSnapshot _snapshot=new();
    private XenoWorld? _world;
    // Registers of the loop: the member (s7), cursor (sp+0x70) and scroll (sp+0x78) last shown, whether the next change
    // is written into the record (sp+0x48), and the confirm forced into the next frame (sp+0x58).
    private int _shownMember,_shownCursor,_shownTop,_shownRow;
    private bool _preview,_forced,_refresh;
    private readonly int[] _named=new int[CharacterEquipRules.Rows];
    public EquipScreenState(CharacterEquipmentCatalog equipment) { _equipment=equipment; }
    public bool IsOpen => _world!=null;
    /// <summary>The party slot being edited (s4).</summary>
    public int Member { get; private set; }
    /// <summary>s6: 0 weapon and accessories, 1 ammunition (character 4 only).</summary>
    public int Page { get; private set; }
    /// <summary>s2.</summary>
    public int Row { get; private set; }
    /// <summary>sp+0x60: the candidate list of the row is open.</summary>
    public bool ListOpen { get; private set; }
    /// <summary>s3 and s1: the cursor inside the eight-row window and the window's first candidate.</summary>
    public int Cursor { get; private set; }
    public int Top { get; private set; }
    /// <summary>sp+0x80: the last list's count less the window, never negative.</summary>
    public int MaxTop { get; private set; }
    public int Count { get; private set; }
    public CharacterState Character => _world!.Roster.Get(_party[Member]);
    /// <summary>T+0xb8: the values last displayed, and those of the snapshot the open list compares them with.</summary>
    public CharacterDisplayStats Shown { get; private set; }
    public CharacterDisplayStats Before => _snapshot.Shown;
    public int Recalculations { get; private set; }
    /// <summary>work[35ch]+32f2h: a value of an open list's preview differed from the snapshot (801d8d3c); the compare bars
    /// and changes stay linked for every row until the list closes (801e0f20).</summary>
    public bool Compared { get; private set; }
    /// <summary>The item 801dff5c describes (its three lines in the lower-left window): the hovered candidate after each
    /// recalculation, the row's equipped item when the row or member changes. 0 describes nothing.</summary>
    public int Described { get; private set; }
    /// <summary>The table of <see cref="Described"/>: an accessory (800337e8) or a weapon (80033848).</summary>
    public bool DescribedAccessory { get; private set; }
    /// <summary>The row ids the equipment names show (801d8ea4 at the loop's head, fp: on entry, a new member, the list
    /// opened, a page switch); a preview written into the record later does not change them.</summary>
    public ReadOnlySpan<int> Named => _named;
    /// <summary>The kind of the candidate list last built (801de5cc): its rows name accessories, else weapons.</summary>
    public bool ListAccessory { get; private set; }
    /// <summary>The next frame acts without input: a change is still to be shown, or a confirm is forced.</summary>
    public bool Settling => IsOpen && (_forced || _refresh || Member!=_shownMember || Cursor!=_shownCursor || Top!=_shownTop || Row!=_shownRow);
    public int Candidate(int index) => _ids[index];
    public int Quantity(int index) => _quantities[index];
    /// <summary>The id a row holds now: a weapon-table id for row 0 and for the ammunition page, an accessory id otherwise.</summary>
    public int Equipped(int row) => CharacterEquipRules.Field(Character,row,Page);
    public bool WeaponRow => Page!=0 || Row==0;
    private ItemStack[] Bank => _world!.Inventory.Categories[WeaponRow?CharacterEquipRules.WeaponBank:CharacterEquipRules.AccessoryBank];

    /// <summary>801e05d0: the entry snapshots the member before anything is recalculated.</summary>
    public bool Open(MainMenuState menu,int member)
    {
        if(IsOpen || menu.Campaign is not { } world || (uint)member>=MainMenuState.PartySlots || menu.Party[member]<0)return false;
        if(world.Inventory.Categories.Length<=CharacterEquipRules.AccessoryBank || world.Inventory.Categories[CharacterEquipRules.WeaponBank].Length!=100 || world.Inventory.Categories[CharacterEquipRules.AccessoryBank].Length!=200)return false;
        _world=world;menu.Party.CopyTo(_party);Member=member;Page=Row=Cursor=Top=MaxTop=Count=0;ListOpen=_preview=_forced=false;
        _shownMember=_shownCursor=_shownTop=_shownRow=None;Compared=false;_refresh=true;Described=0;Shown=default;_snapshot.Take(Character,Shown);return true;
    }
    /// <summary>801d9704 with its third argument clear: the next or previous listed slot, wrapping.</summary>
    private int Step(int slot,int direction) => MainMenuState.StepParty(_party,slot,direction);
    private void CloseList()
    {
        // 801e0ef8 (s7 = ffh on both ways out, 801e0dfc / 801e0e28): the next frame rebuilds the list, recalculates without
        // writing a candidate and describes the row again; the compare flag is cleared (801e0f20).
        Cursor=Top=0;ListOpen=false;_shownCursor=None;_shownMember=None;_preview=false;Compared=false;
    }
    /// <summary>One original frame. Returns false once the screen has been left.</summary>
    public bool Frame(int code)
    {
        if(!IsOpen)return false;
        bool member=Member!=_shownMember;
        // 801e0680: fp or a new member: the equipment names (801d8ea4) and label strips (801de474) of the page.
        if(_refresh || member){for(int row=0;row<_named.Length;row++)_named[row]=Equipped(row);_refresh=false;}
        // 801e06c4: a new scroll position or member rebuilds the list from the snapshot.
        if(Top!=_shownTop || member)
        {
            Count=CharacterEquipRules.Candidates(_equipment,Bank,Character.Id,Row,Page,_snapshot,_ids,_quantities);MaxTop=Math.Max(Count-CharacterEquipRules.Visible,0);
            ListAccessory=!WeaponRow;
        }
        // 801e0788: a new cursor, scroll position or member previews the hovered candidate and recalculates the record.
        if(Cursor!=_shownCursor || Top!=_shownTop || member)
        {
            if(_preview)CharacterEquipRules.Field(Character,Row,Page)=_ids[Top+Cursor];
            _preview=true;_equipment.Recalculate(Character);Shown=CharacterEquipmentCatalog.Display(Character,_equipment.Program);Recalculations++;
            _shownCursor=Cursor;_shownTop=Top;
            // 801d8644 with the list open: a value unlike the snapshot's sets the compare flag.
            if(ListOpen && !Shown.Equals(_snapshot.Shown))Compared=true;
            // 801e0864: 801dff5c(row, cursor, top, page, .., 0) describes the candidate under the cursor.
            Described=_ids[Top+Cursor];DescribedAccessory=!WeaponRow;
        }
        // 801e088c: a new row or member describes the row's equipped item (801dff5c with its flag set) and moves the row cursor.
        if(Row!=_shownRow || member){Described=Equipped(Row);DescribedAccessory=!WeaponRow;_shownRow=Row;}
        _shownMember=Member;
        // 801e0b90: a new weapon on character 4 confirms the ammunition page's first row by itself.
        if(_forced){_forced=false;code=4;}
        if(!ListOpen)
        {
            // Jump table 801c515c.
            switch(code)
            {
                case 0:case 2:if(Character.Id==CharacterEquipRules.Gunner){Page^=1;Row=0;_shownRow=None;_refresh=true;}break;
                case 1:Row=Row+1<CharacterEquipRules.Rows?Row+1:0;break;
                case 3:Row=Row>0?Row-1:CharacterEquipRules.Rows-1;break;
                case 4:_snapshot.Take(Character,Shown);ListOpen=true;Cursor=Top=0;_shownCursor=_shownTop=None;_refresh=true;break;
                case 5:_world=null;return false;
                case 9:case 10:
                    int next=Step(Member,code==9?1:-1);
                    // 801e0d54: the row is kept; the new member is recalculated without a preview write.
                    if(next!=Member){Member=next;Page=0;_preview=false;}
                    break;
            }
            return true;
        }
        switch(code)
        {
            // 801e0ea0 / 801e0ed0: no wrap, and the cursor may rest on rows past the last candidate (id 0).
            case 1:if(++Cursor>=CharacterEquipRules.Visible){Cursor=CharacterEquipRules.Visible-1;if(++Top>MaxTop)Top=MaxTop;}break;
            case 3:if(--Cursor<0){Cursor=0;if(--Top<0)Top=0;}break;
            case 5:_snapshot.Restore(Character);CloseList();break;
            case 4:
                if(CharacterEquipRules.Confirm(_world!,Character,Row,Page,_snapshot))
                {
                    Page^=1;_forced=true;_refresh=true;CharacterEquipRules.Unload(_world!.Inventory.Categories[CharacterEquipRules.WeaponBank],Character);
                }
                _snapshot.Take(Character,Shown);CloseList();break;
        }
        return true;
    }
    public void Abandon() { _world=null; }
}
