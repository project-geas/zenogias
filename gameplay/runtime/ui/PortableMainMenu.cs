// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Engine.Display;
using Xeno.Disc;
using Xeno.Menu;

namespace Xeno.Ui;

/// <summary>Backend-free main menu driving <see cref="MainMenuState"/> and all retail <c>Xeno.Menu</c> sub-screens via <see cref="PortableMenuFramePresenter"/>.</summary>
public sealed class PortableMainMenu : IDisposable
{
    private enum SubScreen { None, Status, Equip, Items, Abilities, Gear, File }

    private readonly PortableMenuFramePresenter _presenter;
    private Action? _closed;
    private MenuProgram? _program;
    private XenoFont? _font;
    private XenoDisc? _disc;
    private string[] _installedNames = [];
    private MenuVram? _menuVram;
    private int _menuTicks;
    private double _accumulator;

    private SubScreen _sub = SubScreen.None;
    private bool _fromStatus;
    private StatusScreenState? _status;
    private EquipScreenState? _equip;
    private ItemsScreenState? _items;
    private AbilitiesScreenState? _abilities;
    private GearScreenState? _gear;
    private FileScreenState? _file;

    public MainMenuState State { get; } = new();
    public MainMenuCatalog? Catalog { get; private set; }
    public bool IsOpen => State.IsOpen;
    public MenuOrderTable? DrawnFrame { get; private set; }

    public PortableMainMenu(IScreenOverlay overlay) =>
        _presenter = new PortableMenuFramePresenter(overlay, "main_menu", order: 60);

    public void Prepare(MainMenuCatalog catalog, XenoDisc disc)
    {
        Catalog = catalog;
        if (_program != null && _disc == disc) return;
        _program = MenuProgram.Load(disc);
        _font = XenoFont.Load(disc);
        _disc = disc;
        _installedNames = XenoNames.Load(disc);
    }

    public bool Present(XenoWorld world, int requestMode, Action closed)
    {
        if (Catalog == null || IsOpen || !State.Open(world, requestMode)) return false;
        _closed = closed;
        _menuTicks = 1;
        _accumulator = 0;
        _sub = SubScreen.None;
        _fromStatus = false;
        LoadMenuVram();
        Draw();
        return true;
    }

    public void Abandon()
    {
        if (!IsOpen) return;
        ResetState();
    }

    public void Close()
    {
        var closed = _closed;
        ResetState();
        closed?.Invoke();
    }

    private void ResetState()
    {
        AbandonSubScreens();
        State.Close();
        _closed = null;
        DrawnFrame = null;
        _presenter.Clear();
    }

    private void AbandonSubScreens()
    {
        _status?.Abandon(); _status = null;
        _equip?.Abandon(); _equip = null;
        _items?.Abandon(); _items = null;
        _abilities?.Abandon(); _abilities = null;
        _gear?.Abandon(); _gear = null;
        _file = null;
        _sub = SubScreen.None;
        _fromStatus = false;
    }

    public void PhysicsProcess(double delta)
    {
        if (!IsOpen) return;
        _accumulator += delta * 60;
        bool step = false;
        while (_accumulator >= 1 - 1e-6) { _accumulator -= 1; _menuTicks++; step = true; }
        if (step && (_menuTicks % 6) == 0) Draw();
    }

    private static int MapSubCode(string action) => action switch
    {
        "ui_left" => 0,
        "ui_up" => 1,
        "ui_right" => 2,
        "ui_down" => 3,
        "ui_accept" => 4,
        "ui_cancel" => 5,
        "ui_page_down" or "battle_r1" => 9,
        "ui_page_up" or "battle_l1" => 10,
        _ => -1,
    };

    public bool HandleInputAction(string action)
    {
        if (!IsOpen) return false;

        if (_sub != SubScreen.None)
            return HandleSubScreenInput(action);

        MainMenuInput? input = action switch
        {
            "ui_right" => MainMenuInput.Right,
            "ui_down" => MainMenuInput.Down,
            "ui_left" => MainMenuInput.Left,
            "ui_up" => MainMenuInput.Up,
            "ui_accept" => MainMenuInput.Accept,
            "ui_cancel" => MainMenuInput.Cancel,
            _ => null,
        };
        if (input is not { } inp) return false;
        var res = State.Press(inp);
        if (res == MainMenuResult.Closed) { Close(); return true; }
        if (res == MainMenuResult.Entered)
            EnterSubScreen(State.Entry);
        Draw();
        return true;
    }

    private void EnterSubScreen(MainMenuEntry entry)
    {
        if (Catalog == null) return;
        switch (entry)
        {
            case MainMenuEntry.Status:
                _status = new StatusScreenState(Catalog.Equipment);
                if (_status.Open(State)) { _sub = SubScreen.Status; _fromStatus = false; }
                break;
            case MainMenuEntry.Equip:
                _equip = new EquipScreenState(Catalog.Equipment);
                if (_equip.Open(State, State.Member)) { if (_equip.Settling) _equip.Frame(EquipScreenState.NoInput); _sub = SubScreen.Equip; _fromStatus = false; }
                break;
            case MainMenuEntry.Items:
                _items = new ItemsScreenState(Catalog.Items, Catalog.Program);
                if (_items.Open(State)) { _sub = SubScreen.Items; _fromStatus = false; }
                break;
            case MainMenuEntry.Abilities:
                if (Catalog.Abilities != null)
                {
                    _abilities = new AbilitiesScreenState(Catalog.Abilities);
                    if (_abilities.Open(State, State.Member)) { _sub = SubScreen.Abilities; _fromStatus = false; }
                }
                break;
            case MainMenuEntry.Gear:
                if (Catalog.Gear != null)
                {
                    _gear = new GearScreenState(Catalog.Gear);
                    if (_gear.Open(State)) { _sub = SubScreen.Gear; _fromStatus = false; }
                }
                break;
            case MainMenuEntry.File:
                _file = new FileScreenState();
                if (_file.Open(State)) { _sub = SubScreen.File; _fromStatus = false; }
                break;
        }
    }

    private bool HandleSubScreenInput(string action)
    {
        int code = MapSubCode(action);
        if (code < 0) return false;

        switch (_sub)
        {
            case SubScreen.Status when _status != null:
            {
                // Allow Left/Right to also cycle party members on keyboard without L1/R1.
                int mapped = code == 2 ? 9 : code == 0 ? 10 : code;
                var res = _status.Press(mapped);
                if (res == StatusScreenResult.Closed)
                {
                    _status = null;
                    _sub = SubScreen.None;
                }
                else if (res == StatusScreenResult.Entered && Catalog != null)
                {
                    if (_status.Option == StatusOption.Equip)
                    {
                        _equip = new EquipScreenState(Catalog.Equipment);
                        if (_equip.Open(State, _status.Member)) { if (_equip.Settling) _equip.Frame(EquipScreenState.NoInput); _sub = SubScreen.Equip; _fromStatus = true; }
                    }
                    else if (_status.Option == StatusOption.Abilities && Catalog.Abilities != null)
                    {
                        _abilities = new AbilitiesScreenState(Catalog.Abilities);
                        if (_abilities.Open(State, _status.Member)) { _sub = SubScreen.Abilities; _fromStatus = true; }
                    }
                }
                break;
            }
            case SubScreen.Equip when _equip != null:
            {
                if (!_equip.Frame(code))
                {
                    _equip = null;
                    if (_fromStatus && _status is { IsOpen: true }) { _status.Returned(); _sub = SubScreen.Status; _fromStatus = false; }
                    else _sub = SubScreen.None;
                }
                else if (_equip.Settling)
                {
                    _equip.Frame(EquipScreenState.NoInput);
                }
                break;
            }
            case SubScreen.Items when _items != null:
            {
                if (!_items.Frame(code))
                {
                    _items = null;
                    _sub = SubScreen.None;
                }
                else if (_items.Settling)
                {
                    _items.Frame(ItemsScreenState.NoInput);
                }
                break;
            }
            case SubScreen.Abilities when _abilities != null:
            {
                if (!_abilities.Frame(code))
                {
                    _abilities = null;
                    if (_fromStatus && _status is { IsOpen: true }) { _status.Returned(); _sub = SubScreen.Status; _fromStatus = false; }
                    else _sub = SubScreen.None;
                }
                break;
            }
            case SubScreen.Gear when _gear != null:
            {
                int mapped = code == 2 ? 9 : code == 0 ? 10 : code;
                var res = _gear.Press(mapped);
                if (res == GearScreenResult.Closed)
                {
                    _gear = null;
                    _sub = SubScreen.None;
                }
                break;
            }
            case SubScreen.File when _file != null:
            {
                var res = _file.Press(code);
                if (res == FileScreenResult.Closed)
                {
                    _file = null;
                    _sub = SubScreen.None;
                }
                break;
            }
        }
        Draw();
        return true;
    }

    private void LoadMenuVram()
    {
        if (_program == null || _font == null || State.Campaign is not { } world) return;
        var vram = new MenuVram(_program, _font, _disc);
        for (int slot = 0; slot < MainMenuState.PartySlots; slot++)
        {
            int character = State.Party[slot];
            if (character < 0) continue;
            vram.Portrait(slot, character);
            vram.PartyStrips(slot, character, world.Roster.Get(character).Gear.Id, id => world.Names.Resolve(id, _installedNames[id]));
        }
        _menuVram = vram;
        _presenter.Invalidate();
        _presenter.Vram = vram.Vram;
    }

    private void Draw()
    {
        if (!IsOpen || _program == null || _font == null || _disc == null || _menuVram == null || State.Campaign is not { } world) return;
        var table = new MenuOrderTable();
        var text = MenuText.For(_disc);

        switch (_sub)
        {
            case SubScreen.Status when _status is { IsOpen: true }:
            {
                var rec = _status.Character;
                _menuVram.StatusPage(rec.WeaponId, rec.Accessories);
                var view = MenuStatusScreen.View(_disc, _status, State.Cursor, State.Members, world.PlayTime);
                MenuStatusScreen.Draw(_program, view, table);
                break;
            }
            case SubScreen.Equip when _equip is { IsOpen: true }:
            {
                var view = MenuEquipScreen.View(_disc, _program, _equip, State.Cursor, State.Members, _menuTicks);
                _menuVram.EquipPage(_equip.Named, _equip.Page);
                _menuVram.EquipList(view, text);
                MenuEquipScreen.Draw(_program, view, table);
                break;
            }
            case SubScreen.Items when _items is { IsOpen: true }:
            {
                var view = MenuItemsScreen.View(_disc, _program, _items, State.Cursor, _menuTicks, world.PlayTime);
                _menuVram.ItemsPage(view, text.ItemName, text.ItemDescription, text.Quantity);
                MenuItemsScreen.Draw(_program, view, table);
                break;
            }
            case SubScreen.Abilities when _abilities is { IsOpen: true }:
            {
                var view = MenuAbilitiesScreen.View(_disc, _program, _abilities, State.Cursor, State.Members, _menuTicks);
                _menuVram.AbilitiesPage(view, text.EtherName, text.EtherDescription, text.Quantity);
                MenuAbilitiesScreen.Draw(_program, view, table, _fromStatus);
                break;
            }
            case SubScreen.Gear when _gear is { IsOpen: true }:
            {
                var rec = _gear.Character;
                var g = _gear.Gear;
                _menuVram.GearPage(rec.Mounted, g.WeaponId, g.SecondaryWeaponId, g.Accessories);
                var view = MenuGearScreen.View(_disc, _program, _gear, State, world.PlayTime);
                MenuGearScreen.Draw(_program, view, table);
                break;
            }
            case SubScreen.File when _file is { IsOpen: true }:
            {
                var view = MenuFileView.Of(State, _file, Array.Empty<byte[]>(), _menuTicks);
                _menuVram.CardIcons(view);
                MenuFileScreen.Draw(_program, view, table, _font);
                break;
            }
            default:
            {
                var view = MenuViews.Main(world, State.Party, State.Cursor, world.PlayTime);
                MenuMainScreen.Draw(_program, view, table);
                break;
            }
        }

        _presenter.Invalidate();
        _presenter.Present(table.Drawn());
        DrawnFrame = table;
    }

    public void Dispose() => _presenter.Dispose();
}
