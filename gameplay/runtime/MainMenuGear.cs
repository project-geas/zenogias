// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text.Json;

namespace Xeno;

/// <summary>The Gear entry's four options by cursor (label row 2 of 801ea1ec: glyphs 318, 317, 316, 319).</summary>
public enum GearOption : byte { Equip,Abilities,GearOption,Boarding }
public enum GearScreenResult : byte { None,Moved,Member,Entered,Boarded,Refused,Closed }
/// <summary>One cell of a Gear ether list (block row +0x348+cell*0x28: +0x13 the EP shown) or option list (+0x5c8: flags +0, fuel +0x24).</summary>
public readonly record struct GearAbility(string Name,string Description,int Cost,bool Party);

/// <summary>The Gear entry's tables (catalogue fields GearEquipment, GearEthers, GearOptionRows, GearOptions, Boarding).</summary>
public sealed class GearMenuCatalog
{
    public const int Options=4,OptionRows=4,Blocks=17;
    public GearEquipmentCatalog Equipment { get; }
    public GearAbility[][] Ethers { get; }
    public GearAbility[][] Rows { get; }
    public string[] Labels { get; }
    /// <summary>Menu texts 0x78 / 0x79, the last option's name on foot and mounted.</summary>
    public string[] Boarding { get; }
    public GearMenuCatalog(JsonElement equipment,JsonElement ethers,JsonElement rows,JsonElement labels,JsonElement boarding,Xeno.Disc.MenuProgramVariants? program=null)
    {
        Equipment=new(equipment,program);Labels=labels.Deserialize<string[]>()!;Boarding=boarding.Deserialize<string[]>()!;
        if(Labels.Length!=Options || Boarding.Length!=2)throw new ArgumentException("The original Gear entry has four options and two boarding texts.");
        Ethers=new GearAbility[ethers.GetArrayLength()][];Rows=new GearAbility[rows.GetArrayLength()][];
        if(Ethers.Length!=Blocks || Rows.Length!=Blocks)throw new ArgumentException("The original Gear blocks define lists for Gears 0..16.");
        int gear=0;
        foreach(var list in ethers.EnumerateArray())
        {
            if(list.GetArrayLength()!=AbilityCatalog.Cells)throw new ArgumentException("The original Gear ether list has twelve cells.");
            var cells=Ethers[gear++]=new GearAbility[AbilityCatalog.Cells];int cell=0;
            foreach(var ether in list.EnumerateArray())cells[cell++]=new(ether.GetProperty("Name").GetString()!,ether.GetProperty("Description").GetString()!,ether.GetProperty("Cost").GetInt32(),false);
        }
        gear=0;
        foreach(var list in rows.EnumerateArray())
        {
            if(list.GetArrayLength()!=OptionRows)throw new ArgumentException("The original Gear option list has four rows.");
            var cells=Rows[gear++]=new GearAbility[OptionRows];int row=0;
            foreach(var option in list.EnumerateArray())cells[row++]=new(option.GetProperty("Name").GetString()!,option.GetProperty("Description").GetString()!,option.GetProperty("Fuel").GetInt32(),option.GetProperty("Party").GetBoolean());
        }
    }
    /// <summary>
    /// 801e4998 (run by the block loader 801c72bc for codes 5 and 6): the fuel of Fix Frame HP, option row 0 +0x24, from the
    /// Gear's maximum HP: ((maxHp/10*2)/9 as a halfword)/10*10, unsigned.
    /// </summary>
    public static int RepairFuel(long maxHp) => (int)(((ulong)maxHp/10*2/9)&0xffff)/10*10;
    /// <summary>The fuel row <paramref name="row"/> of a Gear's option list costs at the moment its list is loaded.</summary>
    public int Fuel(GearState gear,int row) => row==0?RepairFuel(gear.MaxHp):Rows[gear.Id][row].Cost;
}

/// <summary>
/// The Gear entry (801e23cc). It starts on the first party slot whose member has a Gear with the cursor on Equip. Showing a
/// member runs the menu's Gear recalculation (801e3ecc) and forms the Gear page (801e3c2c) through 801dfe2c, so the screen
/// writes the Gear records exactly as the original writes the save block. Every confirm shows the member again.
/// </summary>
public sealed class GearScreenState
{
    private readonly GearMenuCatalog _catalog;
    private readonly int[] _party=new int[MainMenuState.PartySlots];
    private readonly bool[] _gear=new bool[MainMenuState.PartySlots];
    private MainMenuState? _menu;
    private int _shown;
    public GearScreenState(GearMenuCatalog catalog) { _catalog=catalog; }
    public bool IsOpen => _menu!=null;
    public static bool Convertible(int gear) => (uint)gear<GearMenuCatalog.Blocks;
    /// <summary>s2: the party slot on show.</summary>
    public int Member { get; private set; }
    /// <summary>work+0x338.</summary>
    public int Cursor { get; private set; }
    public GearOption Option => (GearOption)Cursor;
    public CharacterState Character => _menu!.Campaign!.Roster.Get(_party[Member]);
    public GearState Gear => Character.Gear;
    public GearDisplayStats Shown { get; private set; }
    /// <summary>s3: the boarding text is Get off (6) while the slot's member is mounted, Get on (0) otherwise.</summary>
    public bool Mounted { get; private set; }
    public int Recalculations { get; private set; }

    /// <summary>801e2250: the first slot whose member has a Gear (work+0x33c+0x60).</summary>
    public bool Open(MainMenuState menu)
    {
        if(IsOpen || menu.Campaign==null || menu.GearMembers==0)return false;
        menu.Party.CopyTo(_party);menu.HasGear.CopyTo(_gear);
        // Gears 17..19 name pilot 15, past the character records: their recalculation writes untyped memory (save+0x18ba).
        for(int slot=0;slot<_party.Length;slot++)if(_gear[slot] && !Convertible(menu.Campaign.Roster.Get(_party[slot]).Gear.Id))return false;
        int first=0;while(!_gear[first])first++;
        _menu=menu;Member=first;Cursor=0;_shown=-1;Show();return true;
    }
    /// <summary>801e2454: a member newly on show is recalculated and displayed (801dfe2c), then its boarding text chosen.</summary>
    private void Show()
    {
        if(_shown==Member)return;
        var world=_menu!.Campaign!;bool patched=_menu.GearPilotPatched;
        _catalog.Equipment.RecalculateMenu(world,Gear,patched);Shown=GearMenuRules.Display(world,Gear,ref patched);_menu.GearPilotPatched=patched;
        Mounted=Character.Mounted;_shown=Member;Recalculations++;
    }
    /// <summary>801d9704 with its third argument set: the next or previous slot whose member has a Gear, wrapping.</summary>
    private int Step(int slot,int direction) => MainMenuState.StepGear(_gear,slot,direction);
    /// <summary>One input code of the loop at 801e2448 (jump table 801c518c).</summary>
    public GearScreenResult Press(int code)
    {
        if(!IsOpen)return GearScreenResult.None;
        switch(code)
        {
            case 1:Cursor=Cursor==0?GearMenuCatalog.Options-1:Cursor-1;return GearScreenResult.Moved;
            case 3:Cursor=Cursor+1<GearMenuCatalog.Options?Cursor+1:0;return GearScreenResult.Moved;
            case 9:Member=Step(Member,1);Show();return GearScreenResult.Member;
            case 10:Member=Step(Member,-1);Show();return GearScreenResult.Member;
            case 5:_menu=null;return GearScreenResult.Closed;
            case 4:
                // 801e2618: Chu-Chu (character 7) has no Equip, Abilities or Gear Option; every confirm shows the member again.
                if(Option!=GearOption.Boarding)
                {
                    if(Character.Id==GearEquipmentCatalog.ChuChu){Returned();return GearScreenResult.Refused;}
                    return GearScreenResult.Entered;
                }
                var result=Board();Returned();return result;
            default:return GearScreenResult.None;
        }
    }
    /// <summary>
    /// 801e27f0: refused with the buzz while the field body is a Gear (80059179); otherwise a mounted member gets off and an
    /// unmounted one with a Gear (+0xa0 != 0xff) gets on. Only the slot's mounted byte (save+0x22b1+slot) is written.
    /// </summary>
    private GearScreenResult Board()
    {
        if(_menu!.GearVariant)return GearScreenResult.Refused;
        var member=Character;
        if(member.Mounted)member.Mounted=false;else if(member.Gear.Id>=0)member.Mounted=true;
        return GearScreenResult.Boarded;
    }
    /// <summary>801e2734.. / 801e28a8: returning from an option, or any confirm, shows the member again (s1 = 0xff).</summary>
    public void Returned() { _shown=-1;Show(); }
    public void Abandon() { _menu=null; }
}
