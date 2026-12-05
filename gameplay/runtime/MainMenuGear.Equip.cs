// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno;

/// <summary>
/// 801df5d0 in Gear mode: the Gear's weapon bytes +0xc..0xf, +4..7 and accessories +9..0xb as they were when the list was
/// opened, and the six shown rows of that moment. Only +0xc, +0xf, +4, +5, +7 and the accessories have typed owners; the
/// screen never edits +0xd, +0xe or +6, so restoring them would rewrite the value they hold.
/// </summary>
public sealed class GearEquipSnapshot
{
    public int Weapon,SecondGun,Primary,Secondary,Tertiary;
    public int[] Accessories { get; } = new int[3];
    public GearDisplayStats Shown;
    public void Take(GearState gear,GearDisplayStats shown)
    {
        Weapon=gear.WeaponId;SecondGun=gear.SecondGunId;Primary=gear.PrimaryWeaponId;Secondary=gear.SecondaryWeaponId;Tertiary=gear.TertiaryWeaponId;gear.Accessories.CopyTo(Accessories,0);Shown=shown;
    }
    /// <summary>801df890 in Gear mode.</summary>
    public void Restore(GearState gear)
    {
        gear.WeaponId=Weapon;gear.SecondGunId=SecondGun;gear.PrimaryWeaponId=Primary;gear.SecondaryWeaponId=Secondary;gear.TertiaryWeaponId=Tertiary;Accessories.CopyTo(gear.Accessories,0);
    }
    /// <summary>The snapshot byte of a row: page 1 is +4+row (+0x2a1), page 0 the weapon (+0x29c) or +8+row (+0x2a5).</summary>
    public int Field(int row,int page) => page!=0?row switch { 0=>Primary,1=>Secondary,3=>Tertiary,_=>throw new NotSupportedException("Gear +6 has no typed owner; the Gear ammunition page never reaches row 2.") }:row==0?Weapon:Accessories[row-1];
    /// <summary>801de66c: ammunition row k is paired with the gun in +0xc+k (+0x29c+row); the page shows rows 0 and 3.</summary>
    public int Gun(int row) => row switch { 0=>Weapon,3=>SecondGun,_=>throw new NotSupportedException("Gear +0xd and +0xe have no typed owner; the Gear ammunition page never reaches rows 1 and 2.") };
}

/// <summary>The rules of the Gear Equip screen (801e05d0 with its third argument set) outside its cursor loop.</summary>
public static class GearEquipRules
{
    public const int WeaponBank=3,AccessoryBank=4,Rows=4,Visible=8,Gunner=4;

    /// <summary>801dfb68 / 801df0d4 in Gear mode: the record byte a row edits (+0xc, +8+row, or +4+row on page 1).</summary>
    public static ref int Field(GearState gear,int row,int page)
    {
        if(page!=0)
            switch(row)
            {
                case 0:return ref gear.PrimaryWeaponId;
                case 1:return ref gear.SecondaryWeaponId;
                case 3:return ref gear.TertiaryWeaponId;
                default:throw new NotSupportedException("Gear +6 has no typed owner; the Gear ammunition page never reaches row 2.");
            }
        if(row==0)return ref gear.WeaponId;
        return ref gear.Accessories[row-1];
    }

    /// <summary>
    /// 801de5cc in Gear mode (filter 801dea80): weapons need the Gear's bit in record +4 (801c8678), a class (+0xf) below 5
    /// and an id below 50; ammunition the Gear's bit, the class of the paired gun and an id from 50; accessories a leading
    /// blank row, then the Gear's bit in record +0 and an exclusive group (+8) that is clear, shared with the accessory this
    /// row held, or not worn in any of the three rows. Returns the count.
    /// </summary>
    public static int Candidates(GearEquipmentCatalog catalog,ItemStack[] bank,int gearId,int row,int page,GearEquipSnapshot snapshot,int[] ids,int[] quantities)
    {
        Array.Clear(ids);Array.Clear(quantities);uint bit=1u<<gearId;int count=0;
        if(page!=0 || row==0)
        {
            var weapons=catalog.Weapons;int paired=page!=0?weapons[snapshot.Gun(row)].Class:0;
            foreach(var stack in bank)
            {
                if((uint)stack.Item>=(uint)weapons.Length)continue;
                var weapon=weapons[stack.Item];
                if((weapon.Compatibility&bit)==0 || (page!=0?weapon.Class!=paired || stack.Item<XenoWorld.FirstAmmunition:weapon.Class>=5 || stack.Item>=XenoWorld.FirstAmmunition))continue;
                ids[count]=stack.Item;quantities[count++]=stack.Quantity;
            }
            return count;
        }
        var accessories=catalog.Accessories;int own=accessories[snapshot.Accessories[row-1]].Group,worn=0;
        foreach(int accessory in snapshot.Accessories)worn|=accessories[accessory].Group;
        count=1;
        foreach(var stack in bank)
        {
            if((uint)stack.Item>=(uint)accessories.Length)continue;
            var accessory=accessories[stack.Item];
            if((accessory.Flags&bit)==0 || accessory.Group!=0 && (own&accessory.Group)==0 && (worn&accessory.Group)!=0)continue;
            ids[count]=stack.Item;quantities[count++]=stack.Quantity;
        }
        return count;
    }

    /// <summary>
    /// The Gear screens' loaded-ammunition byte of a Gear weapon id is save+0x22b6+id (801df244), the same bytes the
    /// character screens reach as +0x2286+id: entry id-2 of the counters. Ids 98 and 99 would be the party lock mask.
    /// </summary>
    public static ref int Counter(XenoWorld world,int id)
    {
        int index=id-2;
        if((uint)index>=(uint)world.AmmunitionCounters.Length)throw new NotSupportedException($"Gear ammunition {id} would use save+0x22b6+{id}, outside the loaded-ammunition counters.");
        return ref world.AmmunitionCounters[index];
    }

    /// <summary>
    /// 801df0d4 in Gear mode: commit the previewed id of a row against the snapshot. A blank weapon or ammunition row puts
    /// the old id back. Loading ammunition whose counter is below 100 drops the old ammunition, and the counter becomes 100.
    /// Returns true only for a new weapon on character 4 (801df3f0).
    /// </summary>
    public static bool Confirm(XenoWorld world,CharacterState member,int row,int page,GearEquipSnapshot snapshot)
    {
        var gear=member.Gear;ref int field=ref Field(gear,row,page);int taken=field,returned=snapshot.Field(row,page);
        if(page!=0)
        {
            if(taken==0){field=returned;return false;}
            ref int counter=ref Counter(world,taken);
            if(counter<100)returned=0;
            counter=100;CharacterEquipRules.Exchange(world.Inventory.Categories[WeaponBank],taken,returned);return false;
        }
        if(row==0)
        {
            if(taken==0){field=returned;return false;}
            CharacterEquipRules.Exchange(world.Inventory.Categories[WeaponBank],taken,returned);return member.Id==Gunner;
        }
        CharacterEquipRules.Exchange(world.Inventory.Categories[AccessoryBank],taken,returned);return false;
    }

    /// <summary>801e0434 in Gear mode: Gear +4 is emptied and its id returns to bank 3 as in the character mode.</summary>
    public static void Unload(ItemStack[] bank,GearState gear) => CharacterEquipRules.UnloadItem(bank,ref gear.PrimaryWeaponId);
}

/// <summary>
/// The Gear entry's Equip option (801e05d0 with its third argument set): the Gear's weapon and three accessories, and for
/// character 4 a second page with the ammunition rows 0 and 3. Moving over candidates writes the Gear record and runs the
/// menu's Gear recalculation and page (801dfe2c); confirm exchanges with banks 3 and 4, cancel restores the snapshot. One
/// <see cref="Frame"/> is one original frame with its input code (8 for none).
/// </summary>
public sealed class GearEquipScreenState
{
    public const int NoInput=8;
    private const int None=0xff;
    private readonly GearEquipmentCatalog _equipment;
    private readonly int[] _party=new int[MainMenuState.PartySlots],_ids=new int[CharacterEquipRules.Listed],_quantities=new int[CharacterEquipRules.Listed];
    private readonly bool[] _gear=new bool[MainMenuState.PartySlots];
    private readonly GearEquipSnapshot _snapshot=new();
    private MainMenuState? _menu;
    private int _shownMember,_shownCursor,_shownTop;
    private bool _preview,_forced;
    public GearEquipScreenState(GearEquipmentCatalog equipment) { _equipment=equipment; }
    public bool IsOpen => _menu!=null;
    public int Member { get; private set; }
    public int Page { get; private set; }
    public int Row { get; private set; }
    public bool ListOpen { get; private set; }
    public int Cursor { get; private set; }
    public int Top { get; private set; }
    public int MaxTop { get; private set; }
    public int Count { get; private set; }
    public CharacterState Character => _menu!.Campaign!.Roster.Get(_party[Member]);
    public GearState Gear => Character.Gear;
    public GearDisplayStats Shown { get; private set; }
    public GearDisplayStats Before => _snapshot.Shown;
    public int Recalculations { get; private set; }
    public bool Settling => IsOpen && (_forced || Member!=_shownMember || Cursor!=_shownCursor || Top!=_shownTop);
    public int Candidate(int index) => _ids[index];
    public int Quantity(int index) => _quantities[index];
    public int Equipped(int row) => GearEquipRules.Field(Gear,row,Page);
    public bool WeaponRow => Page!=0 || Row==0;
    private XenoWorld World => _menu!.Campaign!;
    private ItemStack[] Bank => World.Inventory.Categories[WeaponRow?GearEquipRules.WeaponBank:GearEquipRules.AccessoryBank];

    /// <summary>801e05d0: the entry snapshots the Gear and the six rows the Gear page left in T+0xb8 (<paramref name="shown"/>).</summary>
    public bool Open(MainMenuState menu,int member,GearDisplayStats shown)
    {
        if(IsOpen || menu.Campaign is not { } world || (uint)member>=MainMenuState.PartySlots || !menu.HasGear[member])return false;
        if(world.Inventory.Categories.Length<=GearEquipRules.AccessoryBank || world.Inventory.Categories[GearEquipRules.WeaponBank].Length!=100 || world.Inventory.Categories[GearEquipRules.AccessoryBank].Length!=150)return false;
        _menu=menu;menu.Party.CopyTo(_party);menu.HasGear.CopyTo(_gear);Member=member;Page=Row=Cursor=Top=MaxTop=Count=0;ListOpen=_preview=_forced=false;
        _shownMember=_shownCursor=_shownTop=None;Shown=shown;_equipment.InitializeMenuFields(Gear);_snapshot.Take(Gear,Shown);return true;
    }
    /// <summary>801d9704 with its third argument set: the next or previous slot whose member has a Gear, wrapping.</summary>
    private int Step(int slot,int direction) => MainMenuState.StepGear(_gear,slot,direction);
    private void CloseList()
    {
        Cursor=Top=0;ListOpen=false;_shownCursor=None;_shownMember=None;_preview=false;
    }
    /// <summary>One original frame. Returns false once the screen has been left.</summary>
    public bool Frame(int code)
    {
        if(!IsOpen)return false;
        bool member=Member!=_shownMember;
        if(Top!=_shownTop || member)
        {
            Count=GearEquipRules.Candidates(_equipment,Bank,Gear.Id,Row,Page,_snapshot,_ids,_quantities);MaxTop=Math.Max(Count-GearEquipRules.Visible,0);
        }
        // 801e0840: the Gear mode previews and runs 801dfe2c.
        if(Cursor!=_shownCursor || Top!=_shownTop || member)
        {
            if(_preview)GearEquipRules.Field(Gear,Row,Page)=_ids[Top+Cursor];
            _preview=true;bool patched=_menu!.GearPilotPatched;
            _equipment.RecalculateMenu(World,Gear,patched);Shown=GearMenuRules.Display(World,Gear,ref patched);_menu.GearPilotPatched=patched;Recalculations++;
            _shownCursor=Cursor;_shownTop=Top;
        }
        _shownMember=Member;
        if(_forced){_forced=false;code=4;}
        if(!ListOpen)
        {
            switch(code)
            {
                case 0:case 2:if(Character.Id==GearEquipRules.Gunner){Page^=1;Row=0;}break;
                // 801e0c9c / 801e0cd4: the Gear ammunition page passes over rows 1 and 2.
                case 1:Row=Row+1<GearEquipRules.Rows?Row+1:0;if(Page!=0 && Row is 1 or 2)Row=3;break;
                case 3:Row=Row>0?Row-1:GearEquipRules.Rows-1;if(Page!=0 && Row is 1 or 2)Row=0;break;
                case 4:_snapshot.Take(Gear,Shown);ListOpen=true;Cursor=Top=0;_shownCursor=_shownTop=None;break;
                case 5:_menu=null;return false;
                case 9:case 10:
                    int next=Step(Member,code==9?1:-1);
                    if(next!=Member){Member=next;Page=0;_preview=false;_equipment.InitializeMenuFields(Gear);}
                    break;
            }
            return true;
        }
        switch(code)
        {
            case 1:if(++Cursor>=GearEquipRules.Visible){Cursor=GearEquipRules.Visible-1;if(++Top>MaxTop)Top=MaxTop;}break;
            case 3:if(--Cursor<0){Cursor=0;if(--Top<0)Top=0;}break;
            case 5:_snapshot.Restore(Gear);CloseList();break;
            case 4:
                if(GearEquipRules.Confirm(World,Character,Row,Page,_snapshot))
                {
                    Page^=1;_forced=true;GearEquipRules.Unload(World.Inventory.Categories[GearEquipRules.WeaponBank],Gear);
                }
                _snapshot.Take(Gear,Shown);CloseList();break;
        }
        return true;
    }
    public void Abandon() { _menu=null; }
}
