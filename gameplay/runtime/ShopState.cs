// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text.Json;
using Wol.Engine.Flow;

namespace Xeno;

public readonly record struct ShopStockEntry(int Item,uint Price);
public readonly record struct ShopSaleDefinition(bool Exists,uint Price,bool Allowed);
public enum ShopPage : byte { Closed,Main,Buy,Categories,Sell,Equipped,BuyConfirm,BuyCancel,SellConfirm,SellCancel }
public enum ShopResult : byte { None,Ok,NoSelection,Unavailable,InsufficientGold,StackFull,InventoryFull,Unsellable }

/// <summary>Immutable prices and stock imported from the original merchant and item records.</summary>
public sealed class ShopCatalog
{
    public int Merchant { get; }
    public ReadOnlySpan<ShopStockEntry> Stock => _stock;
    private readonly ShopStockEntry[] _stock;
    private readonly ShopSaleDefinition[] _sales=new ShopSaleDefinition[768];
    public ShopCatalog(JsonElement source)
    {
        if (source.GetProperty("schema").GetInt32()!=1) throw new ArgumentException("Unsupported merchant resource schema.");
        Merchant=source.GetProperty("merchant").GetInt32();
        if ((uint)Merchant>=40) throw new ArgumentException("Invalid original merchant identity.");
        var stock=source.GetProperty("stock");
        if (stock.GetArrayLength()>90) throw new ArgumentException("Invalid original merchant stock count.");
        _stock=new ShopStockEntry[stock.GetArrayLength()];int row=0;
        foreach (var entry in stock.EnumerateArray())
        {
            int item=entry.GetProperty("item").GetInt32();uint price=entry.GetProperty("price").GetUInt32();
            if ((uint)item>=768 || (item&255)==0 || price>65535) throw new ArgumentException("Invalid original shop stock record.");
            _stock[row++]=new(item,price);
        }
        foreach (var entry in source.GetProperty("sales").EnumerateArray())
        {
            int item=entry.GetProperty("item").GetInt32();uint price=entry.GetProperty("price").GetUInt32();
            if ((uint)item>=_sales.Length || (item&255)==0 || price>32767 || _sales[item].Exists) throw new ArgumentException("Invalid original shop sale record.");
            _sales[item]=new(true,price,entry.GetProperty("allowed").GetBoolean());
        }
    }
    public ShopSaleDefinition Sale(int item) => (uint)item<_sales.Length?_sales[item]:default;
}

/// <summary>Menu choices and their invocation. Quantities, money and equipment belong to the actual campaign.</summary>
public sealed class ShopState
{
    private readonly ShopCatalog[] _catalogs;
    private readonly int[][] _baskets;
    public ReadOnlySpan<ShopCatalog> Catalogs => _catalogs;
    public ShopCatalog Catalog { get; private set; }
    public int[] Basket { get; private set; }
    public ShopState(params ShopCatalog[] catalogs)
    {
        if(catalogs.Length is <1 or >40)throw new ArgumentException("A shop owner needs its installed merchant catalogs.");
        _catalogs=catalogs;_baskets=new int[catalogs.Length][];
        for(int index=0;index<catalogs.Length;index++)
        {
            for(int previous=0;previous<index;previous++)if(catalogs[previous].Merchant==catalogs[index].Merchant)throw new ArgumentException("A merchant catalog occurs twice.");
            _baskets[index]=new int[catalogs[index].Stock.Length];
        }
        Catalog=catalogs[0];Basket=_baskets[0];
    }
    public XenoWorld? Campaign { get; private set; }
    public PresentationReceipt? Receipt { get; private set; }
    public ShopPage Page { get; private set; }
    public ShopResult Result { get; private set; }
    public int Selection=2,Category=3,Cursor,Scroll,EquippedCursor;
    public bool Confirmation;
    public readonly int[] SaleQuantities=new int[200];
    public readonly int[] SaleItems=new int[200],SaleSlots=new int[200];
    public readonly CharacterState?[] EquippedChoices=new CharacterState?[11];
    public int SaleCount { get; private set; }
    public int EquippedCount { get; private set; }
    public CharacterState? EquipmentOwner { get; private set; }
    public int SaleCategory { get; private set; }
    public bool SellingEquipped { get; private set; }
    public bool IsOpen => Receipt.HasValue;
    public uint PurchaseTotal
    {
        get { uint sum=0;for (int row=0;row<Basket.Length;row++) sum=checked(sum+(uint)Basket[row]*Catalog.Stock[row].Price);return sum; }
    }
    public uint SaleTotal
    {
        get { uint sum=0;for (int row=0;row<SaleCount;row++) sum=checked(sum+(uint)SaleQuantities[row]*Catalog.Sale(SaleItems[row]).Price);return sum; }
    }
    public uint MoneyOwned => Campaign?.Gold??0;
    public uint MoneyResult => Page is ShopPage.Buy or ShopPage.BuyConfirm or ShopPage.BuyCancel?unchecked(MoneyOwned-PurchaseTotal):unchecked(MoneyOwned+SaleTotal);
    public bool Request(XenoWorld world,in PresentationReceipt receipt,int merchant=-1)
    {
        if (IsOpen || !receipt.Awaited || world.Battle!=null) return false;
        if(merchant<0)merchant=Catalog.Merchant;
        int selected=0;while(selected<_catalogs.Length && _catalogs[selected].Merchant!=merchant)selected++;
        if(selected==_catalogs.Length)return false;
        Catalog=_catalogs[selected];Basket=_baskets[selected];
        Campaign=world;Receipt=receipt;Page=ShopPage.Main;Selection=2;Category=3;Cursor=Scroll=EquippedCursor=0;Confirmation=false;Result=ShopResult.None;
        Array.Clear(Basket);Array.Clear(SaleQuantities);SaleCount=EquippedCount=0;EquipmentOwner=null;SellingEquipped=false;return true;
    }
    public bool Cancel(in PresentationReceipt receipt)
    {
        if (Receipt!=receipt) return false;Receipt=null;Campaign=null;Page=ShopPage.Closed;return true;
    }
    public int Owned(int row) => (uint)row<Catalog.Stock.Length?Campaign!.Inventory.Quantity(Catalog.Stock[row].Item):0;
    public bool CanBuy(int row) => (uint)row<Catalog.Stock.Length && Owned(row)+InBasket(Catalog.Stock[row].Item)<99 && (ulong)PurchaseTotal+Catalog.Stock[row].Price<=MoneyOwned;
    /// <summary>The basket's count of <paramref name="item"/> over every row that lists it (a patched merchant record may list an item twice).</summary>
    private int InBasket(int item) { int sum=0;for (int row=0;row<Basket.Length;row++) if (Catalog.Stock[row].Item==item) sum+=Basket[row];return sum; }
    private bool ListedEarlier(int row) { for (int previous=0;previous<row;previous++) if (Catalog.Stock[previous].Item==Catalog.Stock[row].Item && Basket[previous]>0) return true;return false; }
    public int SaleRemaining(int row)
    {
        if ((uint)row>=SaleCount) return 0;
        if (SellingEquipped)
        {
            int slot=SaleSlots[row];int item=EquipmentOwner!.Accessories[slot];
            return item==(SaleItems[row]&255)?Math.Max(0,1-SaleQuantities[row]):0;
        }
        ref var stack=ref Campaign!.Inventory.Categories[SaleCategory][SaleSlots[row]];
        return stack.Item==(SaleItems[row]&255)?Math.Max(0,stack.Quantity-SaleQuantities[row]):0;
    }
    public void Press(int button,uint availableMask)
    {
        if ((uint)button>5) throw new ArgumentOutOfRangeException(nameof(button));
        if (!IsOpen || Page==ShopPage.Closed) return;
        switch (Page)
        {
            case ShopPage.Main:
                if (button==1) Selection=(Selection+2)%3;
                else if (button==3) Selection=(Selection+1)%3;
                else if (button==5 || button==4 && Selection==0) Page=ShopPage.Closed;
                else if (button==4 && Selection==2) { Array.Clear(Basket);Cursor=Scroll=0;Result=ShopResult.None;Page=ShopPage.Buy; }
                else if (button==4) { Category=3;Page=ShopPage.Categories; }
                break;
            case ShopPage.Categories:
                if (button==1) Category=(Category+3)%4;
                else if (button==3) Category=(Category+1)%4;
                else if (button==5) Page=ShopPage.Main;
                else if (button==4) { if (Category==0) SelectEquipment(availableMask);else SelectSaleCategory(Category==3?0:Category==2?1:2); }
                break;
            case ShopPage.Equipped:
                if (button==5) Page=ShopPage.Categories;
                else if (EquippedCount!=0)
                {
                    if (button==0) EquippedCursor=(EquippedCursor+1)%EquippedCount;
                    else if (button==2) EquippedCursor=(EquippedCursor+EquippedCount-1)%EquippedCount;
                    else if (button==4) SelectEquipmentOwner(EquippedCursor);
                }
                break;
            case ShopPage.Buy:
                if (button==1) {if(Cursor<7)Cursor++;else if(Scroll+8<Basket.Length)Scroll++;}
                else if (button==3) {if(Cursor>0)Cursor--;else Scroll=Math.Max(0,Scroll-1);}
                else if (button==0 && CanBuy(Scroll+Cursor)) Basket[Scroll+Cursor]++;
                else if (button==2 && Scroll+Cursor<Basket.Length && Basket[Scroll+Cursor]>0) Basket[Scroll+Cursor]--;
                else if (button is 4 or 5 && PurchaseTotal>0) { Page=button==4?ShopPage.BuyConfirm:ShopPage.BuyCancel;Confirmation=false; }
                else if (button==5) Page=ShopPage.Main;
                break;
            case ShopPage.Sell:
                if (button==1) { if (Cursor<7) Cursor++;else if (Scroll+8<SaleCount) Scroll++; }
                else if (button==3) { if (Cursor>0) Cursor--;else if (Scroll>0) Scroll--; }
                else if (button is 0 or 2)
                {
                    int row=Cursor+Scroll;
                    if (row<SaleCount)
                    {
                        if (button==0 && SaleRemaining(row)>0) SaleQuantities[row]++;
                        else if (button==2 && SaleQuantities[row]>0) SaleQuantities[row]--;
                    }
                }
                else if (button is 4 or 5 && SaleTotal>0) { Page=button==4?ShopPage.SellConfirm:ShopPage.SellCancel;Confirmation=false; }
                else if (button==5) Page=ShopPage.Categories;
                break;
            case ShopPage.BuyConfirm:
            case ShopPage.BuyCancel:
            case ShopPage.SellConfirm:
            case ShopPage.SellCancel:
                if (button==0) Confirmation=false;
                else if (button==2) Confirmation=true;
                else if (button is 4 or 5)
                {
                    if (button==5) Confirmation=false;
                    if (!Confirmation) Page=Page is ShopPage.BuyConfirm or ShopPage.BuyCancel?ShopPage.Buy:ShopPage.Sell;
                    else if (Page==ShopPage.BuyCancel) { Array.Clear(Basket);Page=ShopPage.Main; }
                    else if (Page==ShopPage.SellCancel) { Array.Clear(SaleQuantities);Page=ShopPage.Categories; }
                    else if (Page==ShopPage.BuyConfirm) Page=Purchase()==ShopResult.Ok?ShopPage.Main:ShopPage.Buy;
                    else Page=Sell()==ShopResult.Ok?ShopPage.Categories:ShopPage.Sell;
                }
                break;
        }
    }
    public ShopResult Purchase()
    {
        var world=Campaign??throw new InvalidOperationException("The shop no longer owns a campaign invocation.");
        var inventory=world.Inventory;uint total=0;bool any=false;Span<int> required=stackalloc int[3];required.Clear();
        for (int row=0;row<Basket.Length;row++)
        {
            int quantity=Basket[row];if (quantity is <0 or >99) return Result=ShopResult.Unavailable;if (quantity==0) continue;
            any=true;var stock=Catalog.Stock[row];int category=stock.Item>>8,item=stock.Item&255,owned=0;bool exists=false;
            if((uint)category>=inventory.Categories.Length)return Result=ShopResult.Unavailable;
            foreach (var slot in inventory.Categories[category]) if (slot.Item==item) { owned=slot.Quantity;exists=true;break; }
            if (owned+InBasket(stock.Item)>99) return Result=ShopResult.StackFull;
            if (!exists && !ListedEarlier(row)) required[category]++;total=checked(total+(uint)quantity*stock.Price);
        }
        if (!any) return Result=ShopResult.NoSelection;
        for(int category=0;category<required.Length;category++)if(required[category]>0)
        {int free=0;foreach(var slot in inventory.Categories[category])if(slot.Item==0)free++;if(required[category]>free)return Result=ShopResult.InventoryFull;}
        if (total>world.Gold) return Result=ShopResult.InsufficientGold;
        // No callbacks or independent state can intervene between validation and mutation.
        for (int row=0;row<Basket.Length;row++) if (Basket[row]>0 && !inventory.Add(Catalog.Stock[row].Item>>8,Catalog.Stock[row].Item&255,Basket[row])) throw new InvalidOperationException("A validated purchase could not update its actual inventory slot.");
        world.Gold-=total;Array.Clear(Basket);return Result=ShopResult.Ok;
    }
    public void SelectSaleCategory(int category)
    {
        var world=Campaign??throw new InvalidOperationException("The shop has no campaign.");
        if ((uint)category>=3 || (uint)category>=world.Inventory.Categories.Length) throw new ArgumentOutOfRangeException(nameof(category));
        SaleCategory=category;SellingEquipped=false;EquipmentOwner=null;SaleCount=Cursor=Scroll=0;Result=ShopResult.None;Array.Clear(SaleQuantities);
        var bank=world.Inventory.Categories[category];
        if (bank.Length>SaleSlots.Length) throw new InvalidOperationException("The original inventory bank exceeds the menu's source capacity.");
        for (int index=0;index<bank.Length;index++)
        {
            ref var slot=ref bank[index];int encoded=category*256+slot.Item;var definition=Catalog.Sale(encoded);
            if (slot.Item==0 || slot.Quantity<=0 || !definition.Exists || !definition.Allowed) continue;
            SaleItems[SaleCount]=encoded;SaleSlots[SaleCount++]=index;
        }
        Page=ShopPage.Sell;
    }
    public void SelectEquipment(uint availableMask)
    {
        var world=Campaign??throw new InvalidOperationException("The shop has no campaign.");
        EquippedCount=EquippedCursor=0;Array.Clear(EquippedChoices);
        for (int id=0;id<11;id++) if ((availableMask&(1u<<id))!=0 && world.Roster.TryGet(id,out var member) && member.Available) EquippedChoices[EquippedCount++]=member;
        Page=ShopPage.Equipped;
    }
    public void SelectEquipmentOwner(int choice)
    {
        if ((uint)choice>=EquippedCount) throw new ArgumentOutOfRangeException(nameof(choice));
        EquipmentOwner=EquippedChoices[choice]!;SellingEquipped=true;SaleCount=Cursor=Scroll=0;Result=ShopResult.None;Array.Clear(SaleQuantities);
        for (int slot=0;slot<3;slot++)
        {
            int item=EquipmentOwner.Accessories[slot],encoded=512+item;var definition=Catalog.Sale(encoded);
            if (item==0 || !definition.Exists || !definition.Allowed) continue;
            SaleItems[SaleCount]=encoded;SaleSlots[SaleCount++]=slot;
        }
        Page=ShopPage.Sell;
    }
    public ShopResult Sell()
    {
        var world=Campaign??throw new InvalidOperationException("The shop no longer owns a campaign invocation.");
        uint total=0;bool any=false;
        for(int row=SaleCount;row<SaleQuantities.Length;row++)if(SaleQuantities[row]!=0)return Result=ShopResult.Unavailable;
        for (int row=0;row<SaleCount;row++)
        {
            int quantity=SaleQuantities[row];if (quantity is <0 or >99) return Result=ShopResult.Unavailable;if (quantity==0) continue;any=true;
            if(SaleItems[row]<=0 || (SaleItems[row]&255)==0)return Result=ShopResult.Unavailable;
            var definition=Catalog.Sale(SaleItems[row]);if (!definition.Exists || !definition.Allowed) return Result=ShopResult.Unsellable;
            if (SellingEquipped)
            {
                if (EquipmentOwner==null || !ReferenceEquals(world.Roster.Get(EquipmentOwner.Id),EquipmentOwner)) return Result=ShopResult.Unavailable;
                int slot=SaleSlots[row],item=EquipmentOwner.Accessories[slot];
                if (quantity!=1 || item!=(SaleItems[row]&255)) return Result=ShopResult.Unavailable;
            }
            else
            {
                ref var stack=ref world.Inventory.Categories[SaleCategory][SaleSlots[row]];
                if (stack.Item!=(SaleItems[row]&255) || stack.Quantity<quantity) return Result=ShopResult.Unavailable;
            }
            total=checked(total+(uint)quantity*definition.Price);
        }
        if (!any) return Result=ShopResult.NoSelection;
        for (int row=0;row<SaleCount;row++)
        {
            int quantity=SaleQuantities[row];if (quantity==0) continue;
            if (SellingEquipped)
            {
                // The source checkout removes the first matching accessory for each
                // selected compact row, including when a later duplicate was chosen.
                int item=SaleItems[row]&255;
                for(int slot=0;slot<3;slot++)if(EquipmentOwner!.Accessories[slot]==item) { EquipmentOwner.Accessories[slot]=0;break; }
            }
            else
            {
                ref var stack=ref world.Inventory.Categories[SaleCategory][SaleSlots[row]];stack.Quantity-=quantity;if (stack.Quantity==0) stack=default;
            }
        }
        world.Gold=(uint)Math.Min(9999999L,(long)world.Gold+total);Array.Clear(SaleQuantities);return Result=ShopResult.Ok;
    }
}
