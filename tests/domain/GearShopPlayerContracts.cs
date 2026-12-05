// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Linq;
using Wol.Engine.Flow;
using Xeno.Disc;

namespace Xeno.Tests.Domain;

internal static class GearShopPlayerContracts
{
    public static void Run(string image)
    {
        using var disc = XenoDisc.OpenImage(image);
        var catalogs = DiscMenuCatalogs.For(disc); int checks = 0;
        foreach (string scenario in new[] { "full", "hp", "fuel", "poor", "multiple" })
        {
            var world = XenoNewGame.Create(disc); world.Gold = scenario == "poor" ? 0u : 10000u;
            foreach (var pilot in world.Roster.Active.Concat(world.Roster.Inactive)) pilot.Available = pilot.Id == 0 || scenario == "multiple" && pilot.Id == 2;
            var state = new XenoFieldState(4, 0, catalogs).GearShop!;
            var receipt = new PresentationReceipt(601, 0, 1);
            if (!state.Request(world, receipt, 2)) throw new Exception("Service fixture could not open the original Gear merchant.");
            // Fixture setup: the listed records' derived fields as 801d6150 leaves them (the merchant's opening recalculates
            // nothing, and New Game's records of Gears not yet held are not consistent with their parts).
            foreach (var pilot in state.Listed())
            {
                catalogs.GearEquipment.Recalculate(pilot);
                pilot.Gear.Hp = scenario == "full" ? pilot.Gear.MaxHp : pilot.Gear.MaxHp / 2;
                pilot.Gear.Fuel = scenario is "full" or "hp" ? pilot.Gear.MaxFuel : pilot.Gear.MaxFuel - 100;
            }
            var owner = new RouteBattlePlayer.GearShopPlayer(); uint before = world.Gold;
            int[] party = world.Roster.Active.Select(p => p.Id).ToArray(); int[] equipment = state.Listed().Select(p => p.Gear.EngineId).ToArray();
            if (owner.Step(state, true) != null) throw new Exception("The workshop player pressed during the opening.");
            for (int frame = 0; state.IsOpen && owner.Decision == "" && frame < 1000; frame++)
            {
                string? action = owner.Step(state, false); if (action == null) continue;
                int code = action switch { "ui_right" => 0, "ui_down" => 1, "ui_left" => 2, "ui_up" => 3, "ui_accept" => 4, "ui_cancel" => 5, "ui_page_down" => 9, _ => throw new Exception(action) };
                if (state.Refuelling) state.QuestionPress(code);
                else if (code == 9) state.CyclePilot(code);
                else if (code == 4 && !state.Options) { if (state.Selection == 0) state.Cancel(receipt); else state.OpenOptions(state.Selection == 3 ? 4 : 2); }
                else if (code == 4) { if (state.Selection != 3 || state.Option != 3) throw new Exception("Service policy opened equipment."); state.OpenFuel(); }
                else state.Move(code);
            }
            if (scenario == "poor")
            {
                if (owner.Decision == "" || !state.IsOpen || world.Gold != before || world.Roster.Get(0).Gear.Fuel == world.Roster.Get(0).Gear.MaxFuel) throw new Exception("An unaffordable service failed to preserve the decision.");
            }
            else
            {
                if (state.IsOpen || owner.Decision != "") throw new Exception($"Service policy did not leave {scenario}: {owner.Decision}");
                foreach (var pilot in world.Roster.Active.Concat(world.Roster.Inactive).Where(p => p.Available))
                    if (pilot.Gear.Hp != pilot.Gear.MaxHp || pilot.Gear.Fuel != pilot.Gear.MaxFuel) throw new Exception($"Service left pilot {pilot.Id} damaged.");
                uint expected = scenario is "full" or "hp" ? before : before - (scenario == "multiple" ? 20u : 10u);
                if (world.Gold != expected) throw new Exception($"Service {scenario} spent {before - world.Gold}, expected {before - expected}.");
            }
            if (!party.SequenceEqual(world.Roster.Active.Select(p => p.Id)) || !equipment.SequenceEqual(world.Roster.Active.Concat(world.Roster.Inactive).Where(p => p.Available).OrderBy(p => p.Id).Select(p => p.Gear.EngineId))) throw new Exception("Service altered party or equipment.");
            checks++;
        }
        Console.WriteLine($"XENO_GEAR_SERVICE_PLAYER checks={checks} failed=0");
        RunEnginePlans(disc,catalogs);
        RunArmorPlans(disc,catalogs);
    }
    private static void RunEnginePlans(XenoDisc disc,DiscMenuCatalogs catalogs)
    {
        int checks=0;
        foreach(string scenario in new[]{"upgrade","exact_price","net_only","poor","already","missing","other_pilot","already_unlisted"})
        {
            var world=XenoNewGame.Create(disc);world.Gold=scenario=="exact_price"?1200u:scenario=="net_only"?800u:scenario=="poor"?1199u:2000u;
            foreach(var member in world.Roster.Active.Concat(world.Roster.Inactive))member.Available=member.Id==0 || (scenario is "other_pilot" or "already_unlisted") && member.Id==2;
            var state=new XenoFieldState(4,0,catalogs).GearShop!;var receipt=new PresentationReceipt(602,0,1);
            int targetPilot=scenario=="other_pilot"?2:0;int target=scenario=="missing"?6:5;
            if(scenario is "already" or "already_unlisted")world.Roster.Get(0).Gear.EngineId=5;
            if(scenario=="already_unlisted")world.Roster.Get(0).Available=false;
            if(scenario=="other_pilot")world.Roster.Get(2).Gear.EngineId=3;
            if(!state.Request(world,receipt,2))throw new Exception("Engine plan could not open native merchant.");
            // Fixture setup as above: derived fields consistent with the parts, resources full.
            foreach(var member in state.Listed()){catalogs.GearEquipment.Recalculate(member);member.Gear.Hp=member.Gear.MaxHp;member.Gear.Fuel=member.Gear.MaxFuel;}
            int[] party=world.Roster.Active.Select(p=>p.Id).ToArray();var before=state.Listed().ToDictionary(p=>p.Id,p=>p.Gear.EngineId);uint gold=world.Gold;
            var player=new RouteBattlePlayer.GearShopPlayer(targetPilot,target);
            RunGearShopPlayer(state,receipt,player,1600);
            bool refused=scenario is "net_only" or "poor" or "missing";
            if(refused)
            {
                if(player.Decision=="" || !state.IsOpen || world.Gold!=gold || before.Any(p=>world.Roster.Get(p.Key).Gear.EngineId!=p.Value))throw new Exception("Engine plan failed to preserve an unavailable transaction: "+scenario);
            }
            else
            {
                uint expected=gold-(scenario is "already" or "already_unlisted"?0u:800u);
                if(state.IsOpen || player.Decision!="" || world.Gold!=expected || world.Roster.Get(targetPilot).Gear.EngineId!=5)throw new Exception($"Engine plan {scenario} did not complete its exact native trade-in: gold={world.Gold} expected={expected}, decision={player.Decision}");
                if(before.Any(p=>p.Key!=targetPilot && world.Roster.Get(p.Key).Gear.EngineId!=p.Value))throw new Exception("Engine plan changed another pilot.");
            }
            if(!party.SequenceEqual(world.Roster.Active.Select(p=>p.Id)))throw new Exception("Engine plan changed party membership.");
            checks++;
        }
        Console.WriteLine($"XENO_GEAR_ENGINE_PLAYER checks={checks} full_price=1200 net_cost=800 failed=0");
    }

    private static void RunArmorPlans(XenoDisc disc,DiscMenuCatalogs catalogs)
    {
        int checks=0;
        foreach(string scenario in new[]{"upgrade","exact_price","net_only","poor","already","missing","other_pilot","already_unlisted","combined"})
        {
            var world=XenoNewGame.Create(disc);
            world.Gold=scenario switch{"exact_price"=>500u,"net_only"=>475u,"poor"=>499u,"combined"=>1820u,_=>1000u};
            foreach(var member in world.Roster.Active.Concat(world.Roster.Inactive))
            {
                member.Available=member.Id==0 || (scenario is "other_pilot" or "already_unlisted") && member.Id==2;
                member.Gear.ArmourId=3;
            }
            int targetPilot=scenario=="other_pilot"?2:0,target=scenario=="missing"?149:6;
            if(scenario is "already" or "already_unlisted")world.Roster.Get(0).Gear.ArmourId=6;
            if(scenario=="already_unlisted")world.Roster.Get(0).Available=false;
            var state=new XenoFieldState(4,0,catalogs).GearShop!;var receipt=new PresentationReceipt(603,0,1);
            if(!state.Request(world,receipt,2))throw new Exception("Armor plan could not open native merchant.");
            foreach(var member in state.Listed()){catalogs.GearEquipment.Recalculate(member);member.Gear.Hp=member.Gear.MaxHp;member.Gear.Fuel=member.Gear.MaxFuel;}
            var before=state.Listed().ToDictionary(p=>p.Id,p=>(p.Gear.ArmourId,p.Gear.EngineId));uint gold=world.Gold;
            int[] party=world.Roster.Active.Select(p=>p.Id).ToArray();
            var player=new RouteBattlePlayer.GearShopPlayer(scenario=="combined"?0:-1,scenario=="combined"?5:0,targetPilot,target);
            RunGearShopPlayer(state,receipt,player,2000);
            bool refused=scenario is "net_only" or "poor" or "missing";
            if(refused)
            {
                if(player.Decision=="" || !state.IsOpen || world.Gold!=gold || before.Any(p=>world.Roster.Get(p.Key).Gear.ArmourId!=p.Value.ArmourId))throw new Exception("Armor plan changed an unavailable transaction: "+scenario);
            }
            else
            {
                uint expected=gold-(scenario is "already" or "already_unlisted"?0u:475u)-(scenario=="combined"?800u:0u);
                if(state.IsOpen || player.Decision!="" || world.Gold!=expected || world.Roster.Get(targetPilot).Gear.ArmourId!=6)throw new Exception($"Armor plan {scenario} did not complete native trade: gold={world.Gold} expected={expected}, decision={player.Decision}");
                if(before.Any(p=>p.Key!=targetPilot && world.Roster.Get(p.Key).Gear.ArmourId!=p.Value.ArmourId))throw new Exception("Armor plan changed another pilot.");
            }
            if(before.Any(p=>world.Roster.Get(p.Key).Gear.EngineId!=(scenario=="combined" && p.Key==0?5:p.Value.EngineId)))throw new Exception("Armor plan changed an unplanned engine.");
            if(!party.SequenceEqual(world.Roster.Active.Select(p=>p.Id)))throw new Exception("Armor plan changed party membership.");
            checks++;
        }
        Console.WriteLine($"XENO_GEAR_ARMOR_PLAYER checks={checks} full_price=500 net_cost=475 failed=0");
    }

    private static void RunGearShopPlayer(GearShopState state,PresentationReceipt receipt,RouteBattlePlayer.GearShopPlayer player,int maxFrames)
    {
        for(int frame=0;state.IsOpen && player.Decision=="" && frame<maxFrames;frame++)
        {
            string? action=player.Step(state,false);if(action==null)continue;
            int code=action switch{"ui_right"=>0,"ui_down"=>1,"ui_left"=>2,"ui_up"=>3,"ui_accept"=>4,"ui_cancel"=>5,"ui_page_down"=>9,_=>throw new Exception(action)};
            if(state.Question!=null)state.QuestionPress(code);
            else if(state.List!=null)state.ListPress(code);
            else if(code==9)state.CyclePilot(code);
            else if(code==4 && !state.Options){if(state.Selection==0)state.Cancel(receipt);else state.OpenOptions(state.Selection==3?4:2);}
            else if(code==4){if(state.Selection==3 && state.Option==3)state.OpenFuel();else state.OpenList();}
            else state.Move(code);
        }
    }
}
