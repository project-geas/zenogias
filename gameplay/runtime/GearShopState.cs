// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text.Json;
using Wol.Engine.Flow;

namespace Xeno;

public enum GearPartKind : byte { Armour,Frame,Engine,Accessory,Weapon }
public readonly record struct GearStockEntry(GearPartKind Kind,int Item);

/// <summary>
/// A question of the Gear merchant (801ccc18(message, second, 1) -> 801cc530 / 801cca40): the message shown, whether the Yes
/// / No cursor shows (work[428h]+143h; not on a notice that a second message follows), the answer under it (s0: Yes after
/// Left, No after Right; it starts on No), the message that follows the notice (ffh none), the total shown (801d0c20, Buy's
/// total question) and what a Yes does.
/// </summary>
public sealed class GearShopQuestion
{
    public int Message { get; set; }
    public int Second { get; init; }=0xff;
    public bool Cursor { get; set; }
    public bool Yes { get; set; }
    public uint? Total { get; init; }
    /// <summary>What a Yes does.</summary>
    public GearShopAnswer Answer { get; init; }
}

/// <summary>What a Yes to a Gear merchant question does: buy the list's parts (801d44fc), leave the list or the sale, sell
/// (801d1f20), refuel (801d5398's paid and partial branches) or restore HP.</summary>
public enum GearShopAnswer : byte { Purchase,LeaveList,Sell,LeaveSale,Refuel,RefuelPartial,Restore,None }

/// <summary>
/// Sell's list (801d2804 -> 801d2784 / 801d27c4 -> 801d2054(count, ids, kind, ...)): the bank's slots with an id and a count
/// (Parts: bank 4, 150 slots; Weapons: bank 3, 100), in slot order; each one's count still held, the count chosen, the first
/// row shown and the cursor row, the sale total (s3) and the gold after it (s4).
/// </summary>
public sealed class GearShopSale
{
    public int Kind { get; init; }
    public int[] Items { get; init; }=[];
    public int[] Held { get; init; }=[];
    public int[] Chosen { get; init; }=[];
    public int Scroll,Cursor;
    public uint Total,After;
    public int CursorItem => Scroll+Cursor<Items.Length?Items[Scroll+Cursor]:0;
}

/// <summary>
/// The list behind Buy's or Tune-up's options while it shows (801d498c(buy, tune)): list <see cref="Kind"/> of the merchant's
/// record (the part kind: Buy's Parts 3, Weapons 4; Tune-up's Armor 0, Frame 1, Engine 2), the first row shown (s2) and the
/// cursor row (s4, 0..7), the counts chosen (work[450h]+4654h), the cost (s6), the gold left (s5) and the trade-in (sp+70h).
/// </summary>
public sealed class GearShopList
{
    public int Kind { get; init; }
    public bool Tune { get; init; }
    public int[] Items { get; init; }=[];
    public readonly int[] Chosen=new int[20];
    public int Scroll,Cursor;
    public uint Cost,Left,TradeIn;
    public int CursorItem => Scroll+Cursor<Items.Length?Items[Scroll+Cursor]:0;
}

public sealed class GearMerchantCatalog
{
    public int Merchant { get; }
    private readonly GearStockEntry[] _stock;
    public ReadOnlySpan<GearStockEntry> Stock => _stock;
    /// <param name="equipment">The disc's Gear parts tables: a stock item must name a record of its kind's table (Perfect Works
    /// Build's merchant 15 sells weapon 101 of a table longer than retail's 100 records).</param>
    public GearMerchantCatalog(JsonElement source, GearEquipmentCatalog equipment)
    {
        Merchant=source.GetProperty("Merchant").GetInt32();if((uint)Merchant>=30)throw new ArgumentException("Invalid original Gear merchant.");
        _stock=source.GetProperty("Stock").Deserialize<GearStockEntry[]>()!;
        if(_stock.Length>100)throw new ArgumentException("Invalid original Gear stock capacity.");
        foreach(var entry in _stock)
        {
            int records=entry.Kind switch { GearPartKind.Armour=>equipment.Armour.Length,GearPartKind.Frame=>equipment.Frames.Length,GearPartKind.Engine=>equipment.Engines.Length,
                GearPartKind.Accessory=>equipment.Accessories.Length,GearPartKind.Weapon=>equipment.Weapons.Length,_=>0 };
            if(entry.Item<0 || entry.Item>=records)throw new ArgumentException($"Invalid original Gear stock item {entry.Kind} {entry.Item} (the table holds {records}).");
        }
    }
}

/// <summary>Owns the merchant invocation. Money, parts and resources belong to the campaign records.</summary>
public sealed class GearShopState
{
    public GearEquipmentCatalog Equipment { get; }
    private readonly GearMerchantCatalog[] _merchants;
    public ReadOnlySpan<GearMerchantCatalog> Merchants => _merchants;
    public GearMerchantCatalog Merchant { get; private set; }
    public XenoWorld? Campaign { get; private set; }
    public PresentationReceipt? Receipt { get; private set; }
    public bool IsOpen => Receipt.HasValue;
    public CharacterState? Pilot { get; private set; }
    /// <summary>The first screen's arc cursor (work+336h: 0 Exit, 1 Sell, 2 Buy, 3 Tune-up); 801cdd74 starts it on Buy.</summary>
    public int Selection { get; private set; }
    public GearShopState(GearEquipmentCatalog equipment,params GearMerchantCatalog[] merchants)
    {
        if(merchants.Length==0)throw new ArgumentException("A Gear shop requires its original merchant stock.");
        Equipment=equipment;_merchants=merchants;Merchant=merchants[0];
    }
    /// <summary>
    /// The merchant opens (801cdd74; its pilots 801c5b64). Opening recalculates no Gear: the overlay's only recalculation
    /// 801d6150 (the one write of the Ether amplifier +54h, zeroed at 801d6428) is called from the list entry 801d4a4c, the
    /// Tune-up return 801d5800 and the part preview 801d3870 / 801d3a0c alone, so a visit for Fuel / Repair (801d57a8 option
    /// 3 -> 801d5398) or Sell keeps the amplifier the main menu's Gear Equip summed (801e44d8). A record saved before Gear
    /// equipment was playable only recovers its part identities (<see cref="GearEquipmentCatalog.InitializeEquipment"/>).
    /// </summary>
    public bool Request(XenoWorld world,in PresentationReceipt receipt,int merchant)
    {
        if(IsOpen || !receipt.Awaited || world.Battle!=null)return false;
        int index=0;while(index<_merchants.Length && _merchants[index].Merchant!=merchant)index++;if(index==_merchants.Length)return false;
        Pilot=null;Campaign=world;
        foreach(var pilot in Listed()){Equipment.InitializeEquipment(pilot.Gear);Pilot??=pilot;}
        if(Pilot==null){Campaign=null;return false;}
        Receipt=receipt;Merchant=_merchants[index];Selection=2;Options=ArcUndimmed=false;Option=OptionCount=0;List=null;return true;
    }
    /// <summary>
    /// The first screen's moves (801cde2c over the pad code work+325h, jump table 801c5010): 1 steps the cursor down the arc
    /// (0 wraps to 3), 3 up (4 wraps to 0). Returns false for a code the first screen does not move on.
    /// </summary>
    public bool Move(int code)
    {
        if(!IsOpen)return false;
        if(Options)
        {
            // 801d5a20 (jump table 801c50c8): 1 down (0 wraps to the count - 1), 3 up (the count wraps to 0), 5 back.
            if(code==1){Option=Option==0?OptionCount-1:Option-1;return true;}
            if(code==3){Option=Option+1>=OptionCount?0:Option+1;return true;}
            if(code==5){Options=false;ArcUndimmed=true;return true;}
            return false;
        }
        // 801cdf7c: a moved cursor builds the arc again (801cd838), over the undimmed packets.
        if(code==1){Selection=Selection==0?3:Selection-1;ArcUndimmed=false;return true;}
        if(code==3){Selection=Selection+1>=4?0:Selection+1;ArcUndimmed=false;return true;}
        return false;
    }
    /// <summary>The list behind an option while it shows (801d498c), or null.</summary>
    public GearShopList? List { get; private set; }

    /// <summary>
    /// Confirm on Buy's options or on Tune-up's first three (801d5a60 -> 801d498c(1, 0) / 801d57a8 -> 801d498c(0, 1)): the
    /// list of the part kind (Buy: 3 + option; Tune-up: the option), its items the merchant's record's ids of that kind
    /// (801d4af4: work+1e30h), nothing chosen, the gold left the gold (8006ef58), then the cursor's part (801d3c78).
    /// First (801d4a2c..801d4aa8) every one of the 11 character records whose Gear byte (+a0h) is not ffh has that Gear
    /// recalculated (801d6150), listed or not; this is where retail drops the Ether amplifier (801d6428).
    /// </summary>
    public bool OpenList()
    {
        if(!IsOpen || !Options || List!=null || Campaign==null)return false;
        bool tune=Selection==3;if(!(Selection==2 || tune && Option<3))return false;
        for(int id=0;id<11;id++)if(Campaign.Roster.TryGet(id,out var character) && (uint)character.Gear.Id<20)Equipment.Recalculate(character);
        int kind=tune?Option:3+Option;var items=new System.Collections.Generic.List<int>();
        foreach(var entry in Merchant.Stock)if((int)entry.Kind==kind)items.Add(entry.Item);
        List=new GearShopList { Kind=kind,Tune=tune,Items=[..items],Left=Campaign.Gold };
        CursorPart();return true;
    }

    /// <summary>A row's flag 80h (801d2b74): a part there, the gold (Tune-up: all of it; Buy: what is left) not below its
    /// price, and for armour, frames and engines the part's flags admitting the pilot's Gear (801c527c).</summary>
    public bool RowBright(int index)
    {
        var list=List;if(list==null || Campaign==null || Pilot==null || (uint)index>=list.Items.Length)return false;
        int item=list.Items[index];uint gold=list.Tune?Campaign.Gold:list.Left;
        // An id 0 inside the copied list (801c6e74) is an empty row: no part there.
        if(item==0)return false;
        return gold>=(uint)Price((GearPartKind)list.Kind,item) && (list.Kind>=3 || Admits((GearPartKind)list.Kind,item,Pilot.Gear.Id));
    }

    /// <summary>801d4c40..801d4ca8 (a moved cursor, Tune-up): the cost is the part's price and the gold left the gold less it plus
    /// the trade-in (half the present part's price) while the row is bright; otherwise nothing.</summary>
    private void CursorPart()
    {
        var list=List!;if(!list.Tune)return;
        int index=list.Scroll+list.Cursor;bool bright=RowBright(index);
        uint price=bright?(uint)Price((GearPartKind)list.Kind,list.Items[index]):0,tradeIn=bright?TradeIn((GearPartKind)list.Kind):0;
        list.Cost=price;list.TradeIn=tradeIn;list.Left=unchecked(Campaign!.Gold-price+tradeIn);
    }

    /// <summary>
    /// The list's pad codes (801d4e44, table 801c50b0): 1 Down and 3 Up move the cursor row (0..7, the first row shown steps
    /// at the ends while rows remain; no wrap), 0 Right and 2 Left (Buy only) choose one more or one fewer of the cursor's part:
    /// more while its row is bright and the chosen, the stored and one stay below 100 (the cost grows by the price, the gold
    /// left falls by it), fewer while one is chosen.
    /// </summary>
    public bool ListMove(int code)
    {
        var list=List;if(list==null || Campaign==null)return false;
        int index=list.Scroll+list.Cursor;
        switch(code)
        {
            case 1:
                if(++list.Cursor>=8){list.Scroll++;if(list.Items.Length-8<list.Scroll)list.Scroll--;list.Cursor=7;}
                break;
            case 3:
                if(--list.Cursor<0){list.Scroll--;if(list.Scroll<0)list.Scroll=0;list.Cursor=0;}
                break;
            case 0:
                if(list.Tune || !RowBright(index))return true;
                {
                    int item=list.Items[index];
                    if(list.Chosen[index]+Stored((GearPartKind)list.Kind,item)+1>=100)return true;
                    uint price=(uint)Price((GearPartKind)list.Kind,item);list.Cost+=price;list.Left=unchecked(list.Left-price);list.Chosen[index]++;
                }
                return true;
            case 2:
                if(list.Tune || (uint)index>=list.Items.Length || list.Chosen[index]==0)return true;
                {
                    uint price=(uint)Price((GearPartKind)list.Kind,list.Items[index]);list.Cost-=price;list.Left=unchecked(list.Left+price);list.Chosen[index]--;
                }
                return true;
            default:return false;
        }
        CursorPart();return true;
    }

    /// <summary>The question over the list, or null.</summary>
    public GearShopQuestion? Question { get; private set; }

    /// <summary>
    /// Confirm (4) and Cancel (5) on the list (801d4e80 / 801d5098). Confirm with nothing to pay (the cost 0) only sounds a
    /// refusal; Buy asks "Total ... Is that okay?" (8fh, 801d0c20's total); Tune-up asks "Change equipment?" (a3h) for an upgrade
    /// (801d4888), otherwise shows the notice afh, then asks b2h. Cancel with something chosen on Buy asks
    /// "Cancel all purchases?" (8ch); otherwise it leaves the list. Returns false when the list is not open.
    /// </summary>
    public bool ListPress(int code)
    {
        var list=List;if(list==null)return false;
        if(Question!=null)return QuestionPress(code);
        if(code==4)
        {
            if(list.Cost==0)return true;
            Question=!list.Tune?new GearShopQuestion { Message=0x8f,Cursor=true,Total=list.Cost }
                :Upgrade()?new GearShopQuestion { Message=0xa3,Cursor=true }:new GearShopQuestion { Message=0xaf,Second=0xb2 };
            return true;
        }
        if(code==5)
        {
            if(list.Cost!=0 && !list.Tune){Question=new GearShopQuestion { Message=0x8c,Cursor=true,Answer=GearShopAnswer.LeaveList };return true;}
            CloseList();return true;
        }
        return ListMove(code);
    }

    /// <summary>801d4888: the cursor's part has a higher id than the Gear's present part of its kind ("Change equipment?",
    /// a3h); otherwise the notice "Chosen equipment has abilities less than or equal to current!" (afh) comes first.</summary>
    private bool Upgrade(){var list=List!;return Present((GearPartKind)list.Kind)<list.CursorItem;}

    /// <summary>801cca40 over the question: Left (2) puts the cursor on Yes, Right (0) on No (while it shows), Confirm (4) answers,
    /// Cancel (5) answers No. A notice's answer shows its second message with the cursor on No.</summary>
    public bool QuestionPress(int code)
    {
        var question=Question!;
        if(code==2 && question.Cursor){question.Yes=true;return true;}
        if(code==0 && question.Cursor){question.Yes=false;return true;}
        if(code is not (4 or 5))return true;
        bool yes=code==4 && question.Yes;
        if(question.Second!=0xff && !question.Cursor){Question=new GearShopQuestion { Message=question.Second,Cursor=true,Answer=question.Answer,Total=question.Total };return true;}
        Question=null;
        switch(question.Answer)
        {
            case GearShopAnswer.Purchase:if(yes){Purchase();CloseList();}break;
            case GearShopAnswer.LeaveList:if(yes)CloseList();break;
            case GearShopAnswer.Sell:if(yes){SaleApply();Sale=null;}break;
            case GearShopAnswer.LeaveSale:if(yes)Sale=null;break;
            default:FuelAnswer(question,yes);break;
        }
        return true;
    }

    /// <summary>Sell's list while it shows, or null.</summary>
    public GearShopSale? Sale { get; private set; }

    /// <summary>Confirm on Sell's options (801d2804): the list of the option's bank (Parts: Gear accessories, bank 4; Weapons:
    /// bank 3), the gold after the sale the gold.</summary>
    public bool OpenSale()
    {
        if(!IsOpen || !Options || Selection!=1 || Sale!=null || Campaign==null)return false;
        int kind=3+Option;var bank=Campaign.Inventory.Categories[kind==3?4:3];
        var items=new System.Collections.Generic.List<int>();var held=new System.Collections.Generic.List<int>();
        foreach(var slot in bank)if(slot.Item!=0 && slot.Quantity!=0){items.Add(slot.Item);held.Add(slot.Quantity);}
        Sale=new GearShopSale { Kind=kind,Items=[..items],Held=[..held],Chosen=new int[items.Count],After=Campaign.Gold };return true;
    }

    /// <summary>The sale price of a part (801d1304: the record's price &gt;&gt; 1).</summary>
    public uint SalePrice(int kind,int item) => (uint)Price((GearPartKind)kind,item)>>1;

    /// <summary>
    /// Sell's pad codes (801d2384, table 801c5050): Down / Up as the list's; Right chooses one more while one is held (the
    /// total and the gold after grow by the sale price), Left one fewer while one is chosen; Confirm with a total asks "Total ...
    /// Is that okay?" (95h), with none sounds a refusal; Cancel with a total asks "Cancel all sales?" (92h), with none leaves.
    /// </summary>
    public bool SalePress(int code)
    {
        var sale=Sale;if(sale==null)return false;
        if(Question!=null)return QuestionPress(code);
        int index=sale.Scroll+sale.Cursor;
        switch(code)
        {
            case 1:if(++sale.Cursor>=8){sale.Scroll++;if(sale.Items.Length-8<sale.Scroll)sale.Scroll--;sale.Cursor=7;}break;
            case 3:if(--sale.Cursor<0){sale.Scroll--;if(sale.Scroll<0)sale.Scroll=0;sale.Cursor=0;}break;
            case 0:
                if((uint)index>=sale.Items.Length || sale.Held[index]-1<0)break;
                {uint price=SalePrice(sale.Kind,sale.Items[index]);sale.Total+=price;sale.After+=price;sale.Chosen[index]++;sale.Held[index]--;}
                break;
            case 2:
                if((uint)index>=sale.Items.Length || sale.Chosen[index]-1<0)break;
                {uint price=SalePrice(sale.Kind,sale.Items[index]);sale.Total-=price;sale.After-=price;sale.Chosen[index]--;sale.Held[index]++;}
                break;
            case 4:if(sale.Total!=0)Question=new GearShopQuestion { Message=0x95,Cursor=true,Total=sale.Total,Answer=GearShopAnswer.Sell };break;
            case 5:if(sale.Total!=0)Question=new GearShopQuestion { Message=0x92,Cursor=true,Answer=GearShopAnswer.LeaveSale };else Sale=null;break;
            default:return false;
        }
        return true;
    }

    /// <summary>801d1f20: the gold becomes the gold after the sale (at most 9999999); each listed part's chosen count comes off
    /// its bank slot, a slot left at 0 loses its id.</summary>
    private void SaleApply()
    {
        var sale=Sale!;var world=Campaign!;var bank=world.Inventory.Categories[sale.Kind==3?4:3];
        world.Gold=Math.Min(sale.After,9999999u);
        for(int index=0;index<sale.Items.Length;index++)
            for(int slot=0;slot<bank.Length;slot++)
                if(bank[slot].Item==sale.Items[index]){bank[slot].Quantity-=sale.Chosen[index];if(bank[slot].Quantity==0)bank[slot]=default;}
    }

    /// <summary>
    /// Confirm on Tune-up's Fuel (801d5398): the Gear's fuel below its maximum asks "Restore HP and fuel? Total ... G." (a6h)
    /// at the cost max(1, (maximum - fuel) / 100) * 10; otherwise HP below its maximum asks "Restore Gear HP?" (b5h, no cost);
    /// otherwise "HP and fuel are at max. No need to restore." (b8h) shows for 3ch frames. The gold shows beside (801d0d4c).
    /// </summary>
    public bool OpenFuel()
    {
        if(!IsOpen || !Options || Selection!=3 || Option!=3 || Pilot==null || Question!=null)return false;
        var gear=Pilot.Gear;uint cost=(uint)Math.Max(1L,(gear.MaxFuel-gear.Fuel)/100)*10;FuelCost=cost;Refuelling=true;
        if(gear.Fuel!=gear.MaxFuel)Question=new GearShopQuestion { Message=0xa6,Cursor=true,Total=cost,Answer=GearShopAnswer.Refuel };
        else if(gear.Hp!=gear.MaxHp)Question=new GearShopQuestion { Message=0xb5,Cursor=true,Answer=GearShopAnswer.Restore };
        else Question=new GearShopQuestion { Message=0xb8,Answer=GearShopAnswer.None };
        return true;
    }
    /// <summary>Whether Fuel's window (slot 5 with the gold) shows, and the refuel's cost.</summary>
    public bool Refuelling { get; private set; }
    public uint FuelCost { get; private set; }

    /// <summary>Fuel's question answered: on a Yes the paid refuel (the gold covering the cost: gold less it, fuel to its maximum)
    /// or "Not enough money. Buy as much as possible?" (a9h); its Yes buys gold / 10 units of 100 fuel (at most the maximum) for
    /// 10 gold each; any refuel or the HP question's Yes restores the Gear's HP.</summary>
    private void FuelAnswer(GearShopQuestion question,bool yes)
    {
        var gear=Pilot!.Gear;var world=Campaign!;bool restore=false;
        if(yes && question.Answer==GearShopAnswer.Refuel)
        {
            if(world.Gold<FuelCost){Question=new GearShopQuestion { Message=0xa9,Cursor=true,Answer=GearShopAnswer.RefuelPartial };return;}
            world.Gold-=FuelCost;gear.Fuel=gear.MaxFuel;restore=true;
        }
        else if(yes && question.Answer==GearShopAnswer.RefuelPartial)
        {
            if(world.Gold!=0)restore=true;
            uint units=world.Gold/10;gear.Fuel=Math.Min(gear.MaxFuel,gear.Fuel+units*100);world.Gold%=10;
        }
        else if(yes && question.Answer==GearShopAnswer.Restore)restore=true;
        if(restore)gear.Hp=gear.MaxHp;
        Refuelling=false;
    }

    /// <summary>
    /// 801d44fc(gold left): the gold becomes the gold left (at most 9999999); each list part chosen goes on: an armour, frame
    /// or engine onto the pilot's Gear (record +8, +2, +3; Tune-up's Yes marks its one row chosen), a Gear weapon or accessory
    /// into its bank (bank 3, 100 slots; bank 4, 150): onto its slot with the count added (99 at most), or the first empty
    /// slot.
    /// </summary>
    private void Purchase()
    {
        var list=List!;var world=Campaign!;
        if(list.Tune)list.Chosen[list.Scroll+list.Cursor]=1;
        world.Gold=Math.Min(list.Left,9999999u);
        for(int index=0;index<list.Items.Length;index++)
        {
            int item=list.Items[index],count=list.Chosen[index];if(item==0 || count==0)continue;
            switch((GearPartKind)list.Kind)
            {
                case GearPartKind.Armour:Pilot!.Gear.ArmourId=item;break;
                case GearPartKind.Frame:Pilot!.Gear.FrameId=item;break;
                case GearPartKind.Engine:Pilot!.Gear.EngineId=item;break;
                default:
                {
                    var bank=world.Inventory.Categories[list.Kind==(int)GearPartKind.Weapon?3:4];bool found=false;
                    for(int slot=0;slot<bank.Length;slot++)if(bank[slot].Item==item){bank[slot].Quantity=Math.Min(99,bank[slot].Quantity+count);found=true;}
                    if(!found)for(int slot=0;slot<bank.Length;slot++)if(bank[slot].Item==0){bank[slot]=new() { Item=item,Quantity=count };break;}
                    break;
                }
            }
        }
    }

    /// <summary>The list left (801d5320): back to the entry's options. Tune-up's caller (801d57e4) then rebuilds the
    /// current Gear at 801d5800/801d6150, whether the list was purchased or cancelled. Buying parts does not do this.</summary>
    public void CloseList()
    {
        bool tune=List?.Tune==true;
        List=null;Question=null;
        if(tune && Pilot is { } pilot)Equipment.Recalculate(pilot);
    }

    /// <summary>The part's flags (armour, frames, engines and Gear accessories their record word +0, Gear weapons +4) admit
    /// Gear <paramref name="gear"/> (801c527c: the flag word and 801d6c88[gear], bit gear).</summary>
    public bool Admits(GearPartKind kind,int item,int gear)
    {
        uint flags=kind switch { GearPartKind.Armour=>Equipment.Armour[item].Flags,GearPartKind.Frame=>Equipment.Frames[item].Flags,GearPartKind.Engine=>Equipment.Engines[item].Flags,GearPartKind.Accessory=>Equipment.Accessories[item].Flags,_=>Equipment.Weapons[item].Compatibility };
        return (uint)gear<32 && (flags&1u<<gear)!=0;
    }

    /// <summary>The Gear's present part of a kind (record +8 armour, +2 frame, +3 engine).</summary>
    public int Present(GearPartKind kind) => kind switch { GearPartKind.Armour=>Pilot!.Gear.ArmourId,GearPartKind.Frame=>Pilot!.Gear.FrameId,GearPartKind.Engine=>Pilot!.Gear.EngineId,_=>throw new ArgumentOutOfRangeException(nameof(kind)) };

    /// <summary>801d3a80 -> 801d3a3c: the stored count of a Gear accessory (bank 4) or weapon (bank 3).</summary>
    public int Stored(GearPartKind kind,int item) => kind switch { GearPartKind.Accessory=>Campaign!.Inventory.Quantity(4<<8|item),GearPartKind.Weapon=>Campaign!.Inventory.Quantity(3<<8|item),_=>0 };

    /// <summary>
    /// 801d1078: the pilot's Gear has the part on: armour +8, frame +2, engine +3, accessories +9..+bh, a weapon below 32h the
    /// weapon +ch or the second gun +fh, from 32h the mounted weapons +4, +5, +7 (the record's +6, +dh and +eh are not part of
    /// the port's Gear record).
    /// </summary>
    public bool Wears(GearPartKind kind,int item,CharacterState pilot)
    {
        var gear=pilot.Gear;
        return kind switch
        {
            GearPartKind.Armour=>gear.ArmourId==item,GearPartKind.Frame=>gear.FrameId==item,GearPartKind.Engine=>gear.EngineId==item,
            GearPartKind.Accessory=>Array.IndexOf(gear.Accessories,item)>=0,
            _=>item<0x32?gear.WeaponId==item || gear.SecondGunId==item:gear.PrimaryWeaponId==item || gear.SecondaryWeaponId==item || gear.TertiaryWeaponId==item,
        };
    }

    /// <summary>
    /// 801d3558(&amp;changes, &amp;falls, item, kind, character): the part put on the pilot's Gear for a moment (a weapon below
    /// 32h as +ch; one from 32h in each of +4, +5, +7 whose weapon's class +fh is the part's; an accessory in place of each worn
    /// one of its group +8 (not 0), or, when none is, of the last of the weakest by +dh), 801d6150 and 801d5f94 run, attack
    /// (+b0h) and defence (+a4h) read against the pilot's values before (work[450h]+46e0h / +4700h), the Gear restored.
    /// </summary>
    public (int Attack,bool AttackFalls,int Defence,bool DefenceFalls) Changes(GearPartKind kind,int item,CharacterState pilot)
    {
        var gear=pilot.Gear;var world=Campaign!;bool patched=false;
        var before=GearMenuRules.Display(world,gear,ref patched);
        int weapon=gear.WeaponId,primary=gear.PrimaryWeaponId,secondary=gear.SecondaryWeaponId,tertiary=gear.TertiaryWeaponId;int[] accessories=(int[])gear.Accessories.Clone();
        if(kind==GearPartKind.Weapon)
        {
            if(item<0x32)gear.WeaponId=item;
            else
            {
                int cls=Equipment.Weapons[item].Class;
                if(Equipment.Weapons[gear.PrimaryWeaponId].Class==cls)gear.PrimaryWeaponId=item;
                if(Equipment.Weapons[gear.SecondaryWeaponId].Class==cls)gear.SecondaryWeaponId=item;
                if(Equipment.Weapons[gear.TertiaryWeaponId].Class==cls)gear.TertiaryWeaponId=item;
            }
        }
        else if(kind==GearPartKind.Accessory)
        {
            int group=Equipment.Accessories[item].Group;bool replaced=false;
            for(int slot=0;slot<3;slot++){int worn=Equipment.Accessories[accessories[slot]].Group;if(worn!=0 && worn==group){gear.Accessories[slot]=item;replaced=true;}}
            if(!replaced)
            {
                int least=0xff,weakest=0;
                for(int slot=0;slot<3;slot++){int strength=Equipment.Accessories[accessories[slot]].Defence;if(least>=strength){least=strength;weakest=slot;}}
                gear.Accessories[weakest]=item;
            }
        }
        Equipment.Recalculate(pilot);patched=false;var after=GearMenuRules.Display(world,gear,ref patched);
        gear.WeaponId=weapon;gear.PrimaryWeaponId=primary;gear.SecondaryWeaponId=secondary;gear.TertiaryWeaponId=tertiary;accessories.CopyTo(gear.Accessories,0);
        Equipment.Recalculate(pilot);
        int attack=(short)after.Attack-(short)before.Attack,defence=(short)after.Defence-(short)before.Defence;
        return (Math.Abs(attack),attack<0,Math.Abs(defence),defence<0);
    }

    /// <summary>The arc's packets were undimmed in place when the options closed and not built since (801cac20's undim).</summary>
    public bool ArcUndimmed { get; private set; }
    /// <summary>Whether the open entry's options show (801d5828's loop) beside the dimmed arc.</summary>
    public bool Options { get; private set; }
    /// <summary>The option cursor (work+338h) and the open entry's option count (work+33ah).</summary>
    public int Option { get; private set; }
    public int OptionCount { get; private set; }
    /// <summary>
    /// Confirm on an entry other than Exit (801cdc68 -> 801d5828): the entry's options open, <paramref name="count"/> of them
    /// (its row of the program's option table), the cursor on the first (801d5888), Tune-up's on its fourth (801d58b8).
    /// </summary>
    public bool OpenOptions(int count)
    {
        if(!IsOpen || Options || Selection==0 || count<=0)return false;
        OptionCount=count;Option=Selection==3?3:0;Options=true;return true;
    }
    /// <summary>
    /// R1 (pad code 9) and L1 (10) on the first screen or the options: 801d0398 steps its index (801d6fdc) over the listed
    /// pilots (work+30ch, count 801d6fd8; nothing with fewer than two), R1 forward and L1 back, wrapping; the pilot is the
    /// index-th listed character in id order (the same list <see cref="Request"/> walks).
    /// </summary>
    public bool CyclePilot(int code)
    {
        if(!IsOpen || Campaign==null || code is not (9 or 10))return false;
        Span<int> listed=stackalloc int[11];int count=0,index=0;
        foreach(var pilot in Listed()){if(pilot==Pilot)index=count;listed[count++]=pilot.Id;}
        if(count<2)return false;
        index=code==9?(index+1<count?index+1:0):(index>0?index-1:count-1);
        return SelectPilot(listed[index]);
    }
    /// <summary>
    /// The pilots the Gear merchant lists (801c5b64 into work+30ch): characters in id order whose bit is in the party frame
    /// masks (8006f364 &amp; 8006f366 &amp; 77fh through 801c5228) and whose Gear byte (record +a0h) is not ffh.
    /// </summary>
    public System.Collections.Generic.IEnumerable<CharacterState> Listed()
    {
        var world=Campaign;if(world==null)yield break;
        for(int id=0;id<11;id++)
            if((0x77f&1<<id)!=0 && world.Roster.TryGet(id,out var pilot) && PartyOrganizationState.Selectable(world,pilot) && (uint)pilot.Gear.Id<20)yield return pilot;
    }
    public bool SelectPilot(int id)
    {
        if(Campaign==null || !Campaign.Roster.TryGet(id,out var pilot) || !PartyOrganizationState.Selectable(Campaign,pilot) || (uint)pilot.Gear.Id>=20)return false;
        // 801d0398 swaps the pilot and the Gear model (801e8030) without recalculating (no call of 801d6150).
        Pilot=pilot;Equipment.InitializeEquipment(pilot.Gear);return true;
    }
    public bool Cancel(in PresentationReceipt receipt)
    {
        if(Receipt!=receipt)return false;Receipt=null;Campaign=null;Pilot=null;return true;
    }
    /// <summary>The disc path's close: the purchases are already in the campaign; the request ends.</summary>
    public bool Finish(in PresentationReceipt receipt) => Cancel(receipt);
    public string Name(GearPartKind kind,int item) => kind switch { GearPartKind.Armour=>Equipment.Armour[item].Name,GearPartKind.Frame=>Equipment.Frames[item].Name,GearPartKind.Engine=>Equipment.Engines[item].Name,GearPartKind.Accessory=>Equipment.Accessories[item].Name,GearPartKind.Weapon=>Equipment.Weapons[item].Name,_=>throw new ArgumentOutOfRangeException(nameof(kind)) };
    public string Description(GearPartKind kind,int item) => kind switch { GearPartKind.Armour=>Equipment.Armour[item].Description,GearPartKind.Frame=>Equipment.Frames[item].Description,GearPartKind.Engine=>Equipment.Engines[item].Description,GearPartKind.Accessory=>Equipment.Accessories[item].Description,GearPartKind.Weapon=>Equipment.Weapons[item].Description,_=>throw new ArgumentOutOfRangeException(nameof(kind)) };
    public int Price(GearPartKind kind,int item) => kind switch { GearPartKind.Armour=>Equipment.Armour[item].Price,GearPartKind.Frame=>Equipment.Frames[item].Price,GearPartKind.Engine=>Equipment.Engines[item].Price,GearPartKind.Accessory=>Equipment.Accessories[item].Price,GearPartKind.Weapon=>Equipment.Weapons[item].Price,_=>throw new ArgumentOutOfRangeException(nameof(kind)) };
    /// <summary>The trade-in of a Tune-up part kind (801d2b74's sp+70h): half the price of the Gear's present part.</summary>
    public uint TradeIn(GearPartKind kind) => (uint)(Price(kind,Present(kind))>>1);
}
