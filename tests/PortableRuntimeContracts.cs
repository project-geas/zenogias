// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Godot;
using Wol.Engine.Host;
using Xeno.Battling;

namespace Xeno.Tests;

/// <summary>
/// Headless Godot verification that Xeno runs end-to-end through <see cref="GodotGameHost"/> and
/// <see cref="XenoApp"/> with zero Godot references in <c>Xeno.Gameplay.dll</c>.
/// </summary>
public partial class PortableRuntimeContracts : Node
{
    private GodotGameHost? _host;
    private int _ticks;
    private bool _verifiedField;
    private bool _verifiedBattle;
    private bool _verifiedWorldMap;
    private bool _verifiedBattling;

    public override void _Ready()
    {
        try
        {
            var gameplayAsm = typeof(XenoApp).Assembly;
            var hostAsm = typeof(EngineBootstrap).Assembly;
            if (gameplayAsm == hostAsm)
                throw new InvalidOperationException("Xeno.Gameplay must be a separate assembly from Xeno.");
            foreach (var r in gameplayAsm.GetReferencedAssemblies())
            {
                if (r.Name is not { } name || (!name.StartsWith("System", StringComparison.Ordinal) && name != "WolEngine.Core" && name != "WolEngine.PS1"))
                    throw new InvalidOperationException("Xeno.Gameplay depends on a forbidden assembly: " + r.Name);
            }
            GD.Print("XENO_ISOLATION_OK");

            _host = new GodotGameHost { Name = "Host" };
            AddChild(_host);
            if (_host.App is not XenoApp app)
                throw new InvalidOperationException("GodotGameHost did not instantiate XenoApp.");
            GD.Print($"XENO_HOST_BOOT_OK title={app.Descriptor.Title} discs={app.Descriptor.DiscCount}");
        }
        catch (Exception ex)
        {
            GD.PushError("XENO_PORTABLE_CONTRACTS_FAIL: " + ex);
            GetTree().Quit(1);
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_host?.App is not XenoApp app) return;
        try
        {
            _ticks++;
            if (_ticks == 5 && !_verifiedField)
            {
                _verifiedField = true;
                // Verify Title Field 490 -> Background layers -> Confirm -> Start Menu -> New Game
                app.EnterField(490, 0);
                if (app.FieldStage == null || app.FieldStage.FieldId != 490)
                    throw new InvalidOperationException("Title Field 490 did not load.");
                if (app.FieldStage.BackgroundChanges < 3)
                    throw new InvalidOperationException($"Title Field 490 did not apply panorama/anchor/gradient background (changes={app.FieldStage.BackgroundChanges}).");
                for (int i = 0; i < 120; i++) app.FieldStage.StepVblank(0);
                for (int i = 0; i < 6; i++) app.FieldStage.StepVblank(0x0020);
                if (app.TitleMenu is not { Visible: true })
                    throw new InvalidOperationException($"Confirm on Title Field 490 did not open PortableTitleMenu. req={app.FieldStage.Menus.Request} pend={app.FieldStage.Menus.Pending} btns={app.FieldStage.Buttons:x} flags0={app.FieldStage.Interpreter.Entities[0].Flags0:x} pc={app.FieldStage.Interpreter.Entities[0].Slots[0].Pc:x4}");
                if (!app.HandleInputAction("ui_accept"))
                    throw new InvalidOperationException("Confirm on PortableTitleMenu did not trigger New Game.");
                if (app.TitleMenu.Visible)
                    throw new InvalidOperationException("PortableTitleMenu did not close on New Game.");
                // Skip Opening Movie (file 15) into Field 4 (Continent of Ignas opening)
                if (!app.HandleInputAction("ui_accept"))
                    throw new InvalidOperationException("Confirm did not skip Opening Movie into Field 4.");
                if (app.FieldStage?.FieldId != 4)
                    throw new InvalidOperationException($"New Game did not enter Field 4 (field={app.FieldStage?.FieldId}).");
                GD.Print("XENO_PORTABLE_TITLE_FLOW_OK field=4");

                // Load Field 60
                app.EnterField(60, 0);
                if (app.FieldStage == null || app.FieldStage.FieldId != 60)
                    throw new InvalidOperationException("PortableFieldStage did not load field 60.");
                GD.Print($"XENO_PORTABLE_FIELD_OK field={app.FieldStage.FieldId}");

                app.OpenMainMenu(0);
                if (app.MainMenu is not { IsOpen: true })
                    throw new InvalidOperationException("PortableMainMenu did not open.");
                app.MainMenu.Close();

                app.FieldStage.State.Menus.Parameter = 0;
                app.OpenMainMenu(Xeno.Field.FieldMenus.Shop);
                if (app.ShopMenu is not { IsOpen: true })
                    throw new InvalidOperationException("PortableShopMenu did not open.");
                app.ShopMenu.Close();

                app.FieldStage.State.Menus.Parameter = 0;
                app.OpenMainMenu(Xeno.Field.FieldMenus.GearShop);
                if (app.GearShopMenu is not { IsOpen: true })
                    throw new InvalidOperationException("PortableGearShopMenu did not open.");
                app.GearShopMenu.Close();

                app.OpenMainMenu(Xeno.Field.FieldMenus.PartyOrganization);
                if (app.PartyMenu is not { IsOpen: true })
                    throw new InvalidOperationException("PortablePartyMenu did not open.");
                app.PartyMenu.Close();

                app.FieldStage.State.Menus.Parameter = 0;
                app.OpenMainMenu(Xeno.Field.FieldMenus.NameEntry);
                if (app.NameEntryMenu is not { IsOpen: true })
                    throw new InvalidOperationException("PortableNameEntryMenu did not open.");
                app.NameEntryMenu.End();
                GD.Print("XENO_PORTABLE_MENU_OK");
            }
            else if (_ticks == 15 && !_verifiedBattle)
            {
                _verifiedBattle = true;
                app.EnterBattle(new Xeno.BattleHandoff(47, 15, true, null));
                if (app.BattleStage == null || app.BattleStage.Formation != 15)
                    throw new InvalidOperationException("PortableBattleStage did not load battle 47.15.");
                GD.Print($"XENO_PORTABLE_BATTLE_OK formation={app.BattleStage.Formation}");
            }
            else if (_ticks == 25 && !_verifiedWorldMap)
            {
                _verifiedWorldMap = true;
                app.EnterWorldMap(0);
                if (app.WorldMapStage == null || app.WorldMapStage.Configuration != 0)
                    throw new InvalidOperationException("PortableWorldMapStage did not load configuration 0.");
                GD.Print($"XENO_PORTABLE_WORLDMAP_OK config={app.WorldMapStage.Configuration}");
            }
            else if (_ticks == 35 && !_verifiedBattling)
            {
                _verifiedBattling = true;
                app.EnterBattling(new BattlingRequest(BattlingLaunch.Bout, BattlingRule.Bout, 0, 1, 1, 0));
                if (app.BattlingStage == null)
                    throw new InvalidOperationException("PortableBattlingStage did not start.");
                GD.Print("XENO_PORTABLE_BATTLING_OK");
            }
            else if (_ticks >= 45)
            {
                GD.Print("XENO_PORTABLE_CONTRACTS_PASS");
                GetTree().Quit(0);
            }
        }
        catch (Exception ex)
        {
            GD.PushError("XENO_PORTABLE_CONTRACTS_FAIL: " + ex);
            GetTree().Quit(1);
        }
    }
}
