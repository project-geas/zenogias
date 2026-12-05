// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Engine.Display;
using Wol.Engine.Flow;
using Xeno.Disc;
using Xeno.Menu;

namespace Xeno.Ui;

/// <summary>Backend-free item merchant menu (menu mode 4) rendered via <see cref="PortableMenuFramePresenter"/>.</summary>
public sealed class PortableShopMenu : IDisposable
{
    private readonly Func<XenoDisc> _getDisc;
    private readonly Action<string> _onError;
    private readonly PortableMenuFramePresenter _presenter;
    private ShopState? _shop;
    private Action? _closed;
    private PresentationReceipt _receipt;
    private MenuProgram? _merchant;
    private XenoFont? _merchantFont;
    private MenuVram? _merchantVram;
    private XenoDisc? _merchantDisc;
    private bool _portraitsLoaded;
    private ShopPage _drawnPage = ShopPage.Closed;
    private double _accumulator, _openingAccumulator;
    private int _sourceTick, _renderedPhase;
    private int _openingFrame = -1, _categoriesFrame = -1, _buyFrame = -1, _sellFrame = -1, _leaveFrame = -1;
    private MenuShopBuyView? _leftBuy;
    private bool _arcUndimmed;

    private bool Animating => _openingFrame >= 0 || _categoriesFrame >= 0 || _buyFrame >= 0 || _sellFrame >= 0 || _leaveFrame >= 0;
    public bool Opening => IsOpen && Animating;
    public bool IsOpen => _shop != null;
    public ShopState? State => _shop;
    public int SourceTick => _sourceTick;
    public MenuOrderTable? DrawnFrame { get; private set; }

    public PortableShopMenu(IScreenOverlay overlay, Func<XenoDisc> getDisc, Action<string> onError)
    {
        _getDisc = getDisc;
        _onError = onError;
        _presenter = new PortableMenuFramePresenter(overlay, "shop_menu", order: 60);
    }

    public bool OpenDisc(ShopState shop, in PresentationReceipt receipt, Action closed)
    {
        if (IsOpen || shop.Receipt != receipt || shop.Campaign == null) return false;
        Prepare(_getDisc());
        _shop = shop;
        _closed = closed;
        _receipt = receipt;
        _sourceTick = _renderedPhase = 0;
        _accumulator = _openingAccumulator = 0;
        _openingFrame = 0;
        _categoriesFrame = _buyFrame = _sellFrame = _leaveFrame = -1;
        _arcUndimmed = false;
        return Show(shop);
    }

    public bool Press(int button)
    {
        if (_shop is not { } state || (uint)button > 5) return false;
        if (Animating) return true;
        var before = state.Page;
        int selected = state.Selection;
        var leaving = before == ShopPage.Buy && _merchant != null ? MenuShopBuyScreen.View(_merchantDisc!, _merchant, state, _sourceTick) : null;
        state.Press(button, state.Campaign!.PartyFrameMask);
        if (before == ShopPage.Main && state.Page == ShopPage.Categories) { _categoriesFrame = 0; _openingAccumulator = 0; }
        if (before == ShopPage.Main && state.Page == ShopPage.Buy) { _buyFrame = 0; _openingAccumulator = 0; }
        if (before == ShopPage.Categories && state.Page == ShopPage.Sell) { _sellFrame = 0; _openingAccumulator = 0; }
        if ((before == ShopPage.Buy && state.Page == ShopPage.Main) || (before == ShopPage.Sell && state.Page == ShopPage.Categories)) { _leaveFrame = 0; _leftBuy = leaving; _openingAccumulator = 0; }
        if (state.Page == ShopPage.Main) _arcUndimmed = before != ShopPage.Main || (_arcUndimmed && state.Selection == selected);
        if (state.Page == ShopPage.Closed) { Close(); return true; }
        if (state.Page is ShopPage.Buy or ShopPage.Sell && before is not (ShopPage.Buy or ShopPage.Sell or ShopPage.BuyConfirm or ShopPage.BuyCancel or ShopPage.SellConfirm or ShopPage.SellCancel)) { _sourceTick = 0; _accumulator = 0; }
        bool ok = Show(state);
        _renderedPhase = Phase(_sourceTick);
        return ok;
    }

    public void Close()
    {
        if (_shop == null) return;
        var receipt = _receipt;
        var closed = _closed;
        var shop = _shop;
        _shop = null;
        _closed = null;
        DrawnFrame = null;
        _drawnPage = ShopPage.Closed;
        _presenter.Clear();
        shop.Cancel(receipt);
        closed?.Invoke();
    }

    private static int Phase(int ticks) => PsxMath.Mod(4 - ticks / 6, 5);

    public void PhysicsProcess(double delta)
    {
        if (_shop is not { } state) return;
        if (Animating)
        {
            _openingAccumulator += delta * 60;
            bool advanced = false;
            while (_openingAccumulator >= 1 - .000001 && Animating)
            {
                _openingAccumulator -= 1;
                advanced = true;
                if (_openingFrame >= 0) _openingFrame++;
                else if (_categoriesFrame >= 0) _categoriesFrame++;
                else if (_buyFrame >= 0) _buyFrame++;
                else if (_sellFrame >= 0) _sellFrame++;
                else { _leaveFrame = -1; _leftBuy = null; }
            }
            if (advanced && !Show(state)) _onError("Original shop presentation failed.");
            return;
        }
        if (state.Page is not (ShopPage.Buy or ShopPage.Sell)) return;
        _accumulator += delta * 60;
        while (_accumulator >= 1 - .000001) { _accumulator -= 1; _sourceTick++; }
        int phase = Phase(_sourceTick);
        if (phase == _renderedPhase) return;
        _renderedPhase = phase;
        if (!Show(state)) _onError("Original shop presentation failed.");
    }

    public bool HandleInputAction(string action)
    {
        if (!IsOpen) return false;
        int button = PortableMenuFramePresenter.MapMenuButton(action);
        if (button < 0) return false;
        if (!Press(button)) _onError("Original shop input failed.");
        return true;
    }

    private void Prepare(XenoDisc disc)
    {
        if (_merchant == null || _merchantDisc != disc)
        {
            _merchant = MenuProgram.Load(disc, 7);
            _merchantFont = XenoFont.Load(disc);
            _merchantVram = new MenuVram(_merchant, _merchantFont, disc);
            _merchantDisc = disc;
            _presenter.Vram = _merchantVram.Vram;
        }
        _portraitsLoaded = false;
        _drawnPage = ShopPage.Closed;
    }

    private bool Show(ShopState state)
    {
        if (state.Campaign == null || state.Page == ShopPage.Closed || (uint)state.Cursor > 7 || state.Scroll < 0) return false;
        if (state.Page == ShopPage.Main && (uint)state.Selection > 2 || state.Page == ShopPage.Categories && (uint)state.Category > 3) return false;
        var program = _merchant ?? throw new InvalidOperationException("The merchant program is not loaded.");
        var vram = _merchantVram!;
        var text = MenuText.For(_merchantDisc!);
        var table = new MenuOrderTable();
        if (!_portraitsLoaded)
        {
            var party = new MainMenuState();
            party.Open(state.Campaign, 0);
            for (int slot = 0; slot < 3; slot++) if (party.Party[slot] >= 0) vram.Portrait(slot, party.Party[slot]);
            _portraitsLoaded = true;
        }
        switch (state.Page)
        {
            case ShopPage.Main:
                if (_drawnPage != ShopPage.Main && _leaveFrame != 0) vram.MenuTexts(MenuShopScreen.ItemTextIds(program), MenuShopScreen.ItemRowBase);
                if (_openingFrame >= 0) { if (MenuShopScreen.Opening(program, _merchantFont!, state.Selection, _openingFrame, table)) _openingFrame = -1; }
                else if (_leaveFrame == 0 && _leftBuy is { } left) MenuShopBuyScreen.Draw(program, left, table, label: false);
                else MenuShopScreen.Main(program, _merchantFont!, state.Selection, table, _arcUndimmed);
                break;
            case ShopPage.Categories:
                if (_drawnPage != ShopPage.Categories) vram.MenuTexts(MenuShopScreen.CategoryTextIds(program), MenuShopScreen.ItemRowBase);
                if (_categoriesFrame >= 0) { if (MenuShopScreen.CategoriesOpening(program, _merchantFont!, state.Category, _categoriesFrame, table)) _categoriesFrame = -1; }
                else MenuShopScreen.SellCategories(program, _merchantFont!, state.Category, table, item: _leaveFrame != 0);
                break;
            case ShopPage.Buy:
            {
                var view = MenuShopBuyScreen.View(_merchantDisc!, program, state, _sourceTick);
                vram.ShopBuyPage(view, text);
                if (_buyFrame >= 0) { if (MenuShopBuyScreen.Entering(program, view, _buyFrame, table)) { _buyFrame = -1; _sourceTick = 0; _accumulator = 0; } }
                else MenuShopBuyScreen.Draw(program, view, table);
                break;
            }
            case ShopPage.Sell:
            {
                var view = MenuShopSellScreen.View(_merchantDisc!, state, _sourceTick);
                vram.ShopSellPage(view, text);
                if (_sellFrame >= 0) { if (MenuShopSellScreen.Entering(program, view, _sellFrame, table)) { _sellFrame = -1; _sourceTick = 0; _accumulator = 0; } }
                else MenuShopSellScreen.Draw(program, view, table);
                break;
            }
            case ShopPage.Equipped:
            {
                if (_drawnPage != ShopPage.Equipped) vram.MessageLines(MenuShopQuestionScreen.ChooseMember);
                var shown = new int[state.EquippedCount];
                for (int i = 0; i < shown.Length; i++) shown[i] = state.EquippedChoices[i]!.Id;
                MenuShopQuestionScreen.Equipped(program, _merchantFont!, shown, state.EquippedCursor, table);
                break;
            }
            default:
            {
                int message = MenuShopQuestionScreen.Message(state.Page) ?? throw new InvalidOperationException($"The merchant page {state.Page} has no drawing.");
                if (_drawnPage != state.Page) vram.MessageLines(message);
                uint? total = state.Page == ShopPage.BuyConfirm ? state.PurchaseTotal : state.Page == ShopPage.SellConfirm ? state.SaleTotal : null;
                MenuShopQuestionScreen.Draw(program, _merchantFont!, message, state.Confirmation, total, state.Selection, table);
                break;
            }
        }
        _presenter.Invalidate();
        _presenter.Present(table.Drawn());
        DrawnFrame = table;
        _drawnPage = _leaveFrame == 0 && state.Page == ShopPage.Main ? ShopPage.Buy : state.Page;
        return true;
    }

    public void Dispose() => _presenter.Dispose();
}
