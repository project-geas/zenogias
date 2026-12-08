// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text.Json;
using Wol.Engine.Flow;

namespace Xeno.Tests.Domain;

internal static class ShopContracts
{
    public static void Run()
    {
        ShopCatalog catalog;
        using (var source=JsonDocument.Parse("""
            {"schema":1,"merchant":1,"stock":[{"item":17,"price":10},{"item":61,"price":20},{"item":90,"price":40}],"sales":[
             {"item":17,"price":5,"allowed":true},{"item":61,"price":10,"allowed":true},{"item":44,"price":9,"allowed":false},
             {"item":257,"price":80,"allowed":true},{"item":259,"price":100,"allowed":true},{"item":514,"price":40,"allowed":true}]}
            """)) catalog=new(source.RootElement);
        var world=new XenoWorld { Gold=100 };var bank=new ItemStack[3];world.Inventory.Categories=[bank,new ItemStack[100],new ItemStack[200],new ItemStack[100],new ItemStack[150]];
        bank[0]=new(){Item=17,Quantity=98};bank[1]=new(){Item=61,Quantity=1};bank[2]=new(){Item=44,Quantity=2};
        var fei=new CharacterState(0){WeaponId=1,Available=true};fei.Accessories[0]=2;var citan=new CharacterState(2){WeaponId=3,Available=true};
        citan.Accessories[0]=2;fei.Accessories[1]=2;
        world.Roster.AddInactive(fei);world.Roster.AddInactive(citan);world.Roster.AddInactive(new(1));world.Roster.SetActive(new[]{0});
        var shop=new ShopState(catalog);var receipt=new PresentationReceipt(3100,0,1);
        if (!shop.Request(world,receipt) || shop.Request(world,receipt) || shop.Cancel(receipt with { Sequence=2 })) throw new Exception("Shop invocation ownership is not exact.");
        shop.Basket[0]=1;shop.Basket[1]=99;
        if (shop.Purchase()!=ShopResult.StackFull || bank[0].Quantity!=98 || bank[1].Quantity!=1 || world.Gold!=100) throw new Exception("A rejected later purchase row partially committed an earlier item.");
        shop.Basket[1]=2;
        if (shop.Purchase()!=ShopResult.Ok || bank[0].Quantity!=99 || bank[1].Quantity!=3 || world.Gold!=50 || !ReferenceEquals(bank,world.Inventory.Categories[0])) throw new Exception("Purchase replaced the inventory or missed its actual quantities/currency.");
        bank[0].Quantity=97;shop.Basket[0]=1;shop.Basket[2]=1;
        if (shop.Purchase()!=ShopResult.InventoryFull || bank[0].Quantity!=97 || bank[2].Item!=44 || world.Gold!=50) throw new Exception("A full inventory changed before the complete basket was validated.");
        bank[2]=default;world.Gold=1;
        if (shop.Purchase()!=ShopResult.InsufficientGold || bank[0].Quantity!=97 || bank[2].Item!=0 || world.Gold!=1) throw new Exception("An unaffordable purchase committed items before validating currency.");
        Array.Clear(shop.Basket);world.Gold=50;
        shop.SelectSaleCategory(0);
        if (shop.SaleCount!=2 || shop.SaleSlots[0]!=0 || shop.SaleItems[1]!=61) throw new Exception("Shop sale rows do not address the original inventory order.");
        shop.SaleQuantities[0]=1;shop.SaleQuantities[1]=4;
        if (shop.Sell()!=ShopResult.Unavailable || bank[0].Quantity!=97 || bank[1].Quantity!=3 || world.Gold!=50) throw new Exception("A rejected later sale row partially removed another item.");
        shop.SaleQuantities[1]=3;
        if (shop.Sell()!=ShopResult.Ok || bank[0].Quantity!=96 || bank[1].Item!=0 || world.Gold!=85) throw new Exception("Sale did not clear its exhausted original slot and credit actual currency.");
        shop.SelectEquipment(7);
        if (shop.EquippedCount!=2 || !ReferenceEquals(shop.EquippedChoices[0],fei) || !ReferenceEquals(shop.EquippedChoices[1],citan)) throw new Exception("Equipment choices copied or reordered canonical roster records.");
        shop.SelectEquipmentOwner(1);shop.SaleQuantities[0]=1;citan.Accessories[0]=7;
        if (shop.Sell()!=ShopResult.Unavailable || citan.Accessories[0]!=7 || world.Gold!=85) throw new Exception("An equipment sale accepted a changed selection or restored a copied character.");
        citan.Accessories[0]=2;world.Gold=9999990;
        if (shop.MoneyResult!=10000030) throw new Exception("The original sale preview applied the currency cap before checkout.");
        if (shop.Sell()!=ShopResult.Ok || citan.WeaponId!=3 || citan.Accessories[0]!=0 || world.Gold!=9999999 || !ReferenceEquals(world.Roster.Get(2),citan)) throw new Exception("Equipment sale replaced an inactive record or missed the original currency cap.");
        shop.SelectEquipmentOwner(0);
        if (shop.SaleCount!=2 || shop.SaleItems[0]!=514 || shop.SaleItems[1]!=514) throw new Exception("Equipped accessory addresses lost their category or canonical slot.");
        shop.SaleQuantities[0]=1;shop.SaleQuantities[1]=1;
        if (shop.SaleRemaining(1)!=0 || shop.Sell()!=ShopResult.Ok || fei.WeaponId!=1 || fei.Accessories[0]!=0 || fei.Accessories[1]!=0 || !ReferenceEquals(fei,world.Roster.Active[0])) throw new Exception("Equipped sale did not mutate the active character's actual equipment.");
        bank[0]=new(){Item=17,Quantity=10};shop.SelectSaleCategory(0);
        long bytes=0;
        for (int stage=0;stage<2;stage++)
        {
            long before=GC.GetAllocatedBytesForCurrentThread();
            for (int repeat=0;repeat<10000;repeat++)
            {
                world.Gold=100;shop.Basket[0]=1;
                if (shop.Purchase()!=ShopResult.Ok) throw new Exception("A repeated valid purchase failed.");
                shop.SaleQuantities[0]=1;if (shop.Sell()!=ShopResult.Ok) throw new Exception("A repeated valid sale failed.");
            }
            bytes=GC.GetAllocatedBytesForCurrentThread()-before;
        }
        if (bytes!=0 || bank[0].Quantity!=10 || world.Gold!=95 || !ReferenceEquals(bank,world.Inventory.Categories[0])) throw new Exception("Shop transactions allocate or replace the authoritative inventory: "+bytes);
        if (!shop.Cancel(receipt) || shop.IsOpen || shop.Campaign!=null || shop.Cancel(receipt)) throw new Exception("Shop cancellation retained its source invocation.");
        RepeatedStock();
        shop.Request(world,receipt with { Sequence=2 });
        shop.Press(4,5);shop.Press(0,5);shop.Press(4,5);
        if (shop.Page!=ShopPage.BuyConfirm || shop.Confirmation) throw new Exception("Checkout lost its original default No selection.");
        shop.Press(2,5);shop.Press(4,5);
        if (shop.Page!=ShopPage.Main || shop.Result!=ShopResult.Ok || world.Gold!=85 || bank[0].Quantity!=11) throw new Exception("Original buy/right/checkout/yes input did not commit once and return to the main menu.");
        shop.Cancel(shop.Receipt!.Value);
        ShopCatalog equipmentCatalog;
        using(var source=JsonDocument.Parse("""
            {"schema":1,"merchant":3,"stock":[{"item":257,"price":10},{"item":258,"price":10},{"item":272,"price":10},{"item":513,"price":10},{"item":514,"price":10},{"item":528,"price":10},{"item":529,"price":10},{"item":602,"price":10},{"item":604,"price":10}],"sales":[]}
            """))equipmentCatalog=new(source.RootElement);
        var equipmentWorld=new XenoWorld{Gold=1000};equipmentWorld.Inventory.Categories=[new ItemStack[1],new ItemStack[1],new ItemStack[1]];
        var weapons=equipmentWorld.Inventory.Categories[1];var accessories=equipmentWorld.Inventory.Categories[2];weapons[0]=new(){Item=99,Quantity=1};
        var merchants=new ShopState(catalog,equipmentCatalog);var equipmentReceipt=receipt with{Sequence=10};
        if(!merchants.Request(equipmentWorld,equipmentReceipt,3) || !ReferenceEquals(merchants.Catalog,equipmentCatalog) || merchants.Basket.Length!=9)throw new Exception("A merchant selected another stock resource.");
        merchants.Press(4,0);for(int down=0;down<8;down++)merchants.Press(1,0);merchants.Press(0,0);
        if(merchants.Scroll!=1 || merchants.Cursor!=7 || merchants.Basket[8]!=1)throw new Exception("The equipment shop cannot select a stock row beyond the first eight.");
        merchants.Basket[0]=1;
        if(merchants.Purchase()!=ShopResult.InventoryFull || accessories[0].Item!=0 || equipmentWorld.Gold!=1000)throw new Exception("A full weapon bank partially committed an accessory purchase.");
        weapons[0]=default;
        if(merchants.Purchase()!=ShopResult.Ok || weapons[0].Item!=1 || accessories[0].Item!=92 || equipmentWorld.Gold!=980 || !ReferenceEquals(weapons,equipmentWorld.Inventory.Categories[1]) || !ReferenceEquals(accessories,equipmentWorld.Inventory.Categories[2]))throw new Exception("Equipment purchases did not use their canonical inventory banks.");
        merchants.Cancel(equipmentReceipt);
        if(!merchants.Request(equipmentWorld,equipmentReceipt with{Sequence=11},1) || !ReferenceEquals(merchants.Catalog,catalog) || merchants.Basket.Length!=3 || merchants.PurchaseTotal!=0)throw new Exception("Returning to the item merchant retained another merchant's selection or basket.");
        merchants.Cancel(merchants.Receipt!.Value);
        Console.WriteLine($"XENO_TYPED_SHOP_TRANSACTIONS_PASS runtime_bytes={bytes} repeat=10000 validate_before_mutation=1 purchase=1 inventory_sale=1 equipment_sale=1 canonical_active_and_inactive=1 ordered_slots=1 currency_cap=1 changed_selection_rejected=1 exact_cancel=1 source_checkout=1 no_inventory_or_character_drafts=1 released_json=1");
    }
    /// <summary>A merchant record may list one item twice (Perfect Works Build does): both rows count toward the item's
    /// 99 and its one new inventory slot.</summary>
    private static void RepeatedStock()
    {
        ShopCatalog catalog;
        using (var source=JsonDocument.Parse("""{"schema":1,"merchant":2,"stock":[{"item":17,"price":1},{"item":17,"price":1}],"sales":[]}""")) catalog=new(source.RootElement);
        var world=new XenoWorld { Gold=1000 };var bank=new ItemStack[2];world.Inventory.Categories=[bank,new ItemStack[100],new ItemStack[200],new ItemStack[100],new ItemStack[150]];
        bank[0]=new(){Item=17,Quantity=97};bank[1]=new(){Item=61,Quantity=1};
        var shop=new ShopState(catalog);var receipt=new PresentationReceipt(3101,0,1);
        if (!shop.Request(world,receipt)) throw new Exception("The repeated-stock shop did not open.");
        shop.Basket[0]=1;if (!shop.CanBuy(1)) throw new Exception("The second row of a repeated item refused a purchase within 99.");
        shop.Basket[1]=1;if (shop.CanBuy(0) || shop.CanBuy(1)) throw new Exception("Repeated rows let one item pass 99.");
        if (shop.Purchase()!=ShopResult.Ok || bank[0].Quantity!=99 || world.Gold!=998) throw new Exception("Repeated rows did not buy into the one stack.");
        // One free slot left: the two rows share it.
        bank[0]=new();shop.Basket[0]=1;shop.Basket[1]=1;
        if (shop.Purchase()!=ShopResult.Ok || bank[0].Item!=17 || bank[0].Quantity!=2 || bank[1].Item!=61) throw new Exception("Repeated rows asked for one free slot each.");
    }
}
