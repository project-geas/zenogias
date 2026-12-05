// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Engine.Display;
using Wol.Engine.Flow;
using Xeno.Disc;
using Xeno.Menu;

namespace Xeno.Ui;

/// <summary>Backend-free Gear shop menu (menu mode 5) rendered via <see cref="PortableMenuFramePresenter"/>.</summary>
public sealed class PortableGearShopMenu : IDisposable
{
    private readonly Func<XenoDisc> _getDisc;
    private readonly PortableMenuFramePresenter _presenter;
    private GearShopState? _state;
    private Action? _closed;
    private PresentationReceipt _receipt;
    private MenuProgram? _program;
    private XenoFont? _font;
    private MenuVram? _vram;
    private XenoDisc? _disc;
    private double _accumulator;
    private int _tick;

    public bool IsOpen => _state != null;
    public GearShopState? State => _state;
    public MenuOrderTable? DrawnFrame { get; private set; }

    public PortableGearShopMenu(IScreenOverlay overlay, Func<XenoDisc> getDisc)
    {
        _getDisc = getDisc;
        _presenter = new PortableMenuFramePresenter(overlay, "gear_shop_menu", order: 60);
    }

    public bool OpenDisc(GearShopState state, in PresentationReceipt receipt, Action closed)
    {
        if (IsOpen || state.Receipt != receipt || state.Campaign == null) return false;
        var disc = _getDisc();
        if (_program == null || _disc != disc)
        {
            _program = MenuProgram.Load(disc, 8);
            _font = XenoFont.Load(disc);
            _vram = new MenuVram(_program, _font, disc);
            _disc = disc;
            _presenter.Vram = _vram.Vram;
        }
        _state = state;
        _receipt = receipt;
        _closed = closed;
        _accumulator = 0;
        _tick = 0;
        Draw();
        return true;
    }

    public void Close()
    {
        if (_state == null) return;
        var receipt = _receipt;
        var closed = _closed;
        var state = _state;
        _state = null;
        _closed = null;
        DrawnFrame = null;
        _presenter.Clear();
        state.Cancel(receipt);
        closed?.Invoke();
    }

    public bool Press(int button)
    {
        if (_state is not { } state || (uint)button > 5) return false;
        if (state.Question != null) state.QuestionPress(button);
        else if (state.List != null) state.ListPress(button);
        else if (state.Sale != null) state.SalePress(button);
        else if (button == 5) { Close(); return true; }
        else state.Move(button);
        if (!state.IsOpen) { Close(); return true; }
        Draw();
        return true;
    }

    public void PhysicsProcess(double delta)
    {
        if (_state == null) return;
        _accumulator += delta * 60;
        bool step = false;
        while (_accumulator >= 1 - 1e-6) { _accumulator -= 1; _tick++; step = true; }
        if (step && (_tick % 6) == 0) Draw();
    }

    public bool HandleInputAction(string action)
    {
        if (!IsOpen) return false;
        int button = PortableMenuFramePresenter.MapMenuButton(action);
        if (button < 0) return false;
        return Press(button);
    }

    private void Draw()
    {
        if (_state is not { } state || _program == null || _font == null || _vram == null || _disc == null) return;
        var table = new MenuOrderTable();
        MenuGearShopScreen.Main(_program, _font, MenuGearShopScreen.View(state), table);
        _presenter.Invalidate();
        _presenter.Present(table.Drawn());
        DrawnFrame = table;
    }

    public void Dispose() => _presenter.Dispose();
}
