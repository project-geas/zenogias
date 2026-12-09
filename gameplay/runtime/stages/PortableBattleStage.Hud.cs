// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using Xeno.Battle;
using Xeno.Combat;
using Xeno.Disc;
using Xeno.Field;
using Xeno.Menu;
using Xeno.Ui;

namespace Xeno.Stages;

public sealed partial class PortableBattleStage
{
    private byte[] _enemyNames = [];
    private BattleBank? _battleBank;
    private byte[]? _footTechniqueLines;
    private byte[]? _gearTechniqueLines;
    private byte[]? _specialOptionLines;

    // HUD tracking state
    private int _enemyNameTurnSlot = -1;
    private int _cockpitTurnSlot = -1;
    private bool _cockpitTurnMounted;
    private bool _arrowsBuilt;
    private bool _listOpen;
    private BattleSelectionKind _listKind;
    private int _listSlot = -1;
    private long _listRevision = -1;

    // Victory results screen state
    private bool _resultsActive;
    private int _resultsFrames;
    private readonly List<MenuPacket> _resultsPackets = new();
    private bool _resultsBuilt;

    private void InitBattleHudExtras(XenoDisc disc)
    {
        try
        {
            var setFile = disc.DirectoryFile(BattleSource.EnemyDirectory, _enemySet * 2);
            if (setFile.Length >= 0x32)
            {
                int nameOffset = BinaryPrimitives.ReadUInt16LittleEndian(setFile.AsSpan(0x30));
                if ((uint)nameOffset < (uint)setFile.Length)
                    _enemyNames = setFile.AsSpan(nameOffset).ToArray();
            }
        }
        catch { _enemyNames = []; }
    }

    private BattleBank GetBattleBank() => _battleBank ??= new BattleBank(_disc);

    private void SyncHudSubsystems(BattleState state, int hudMode)
    {
        SyncEnemyName(state);
        SyncCockpit(state);
        SyncTargetArrows(state);
        SyncLists(state, hudMode);
    }

    private void SyncEnemyName(BattleState state)
    {
        if (_hud.Labels == null) return;
        int slot = state.Cycle.Slot;
        bool enemyTurn = slot is >= 3 and < BattleState.SlotCount
            && state.Cycle.Stage == TurnStage.Active
            && state[slot].Filled;
        if (enemyTurn)
        {
            if (_enemyNameTurnSlot != slot)
            {
                _enemyNameTurnSlot = slot;
                if (_enemyNames.Length > 0)
                {
                    var name = BattleInterfaceSource.Entry(_enemyNames, state[slot].EnemyType);
                    if (name is { Length: > 0 })
                        _hud.Labels.EnemyName(name);
                }
            }
        }
        else if (_enemyNameTurnSlot >= 0)
        {
            _enemyNameTurnSlot = -1;
            _hud.Labels.HideAll();
        }
    }

    private void SyncCockpit(BattleState state)
    {
        GearCockpit.Flags(Encounter, out bool shown, out bool decorated, out int cockpitSlot);
        if (cockpitSlot is >= 0 and < 3 && state[cockpitSlot].Filled && state[cockpitSlot].Mounted)
        {
            var actor = state[cockpitSlot];
            var ch = actor.Character;
            var gear = ch.Gear;
            if (_cockpitTurnSlot != cockpitSlot || !_cockpitTurnMounted)
            {
                _cockpitTurnSlot = cockpitSlot;
                _cockpitTurnMounted = true;
                if (ch.Id != 7 && gear.MaxHp >= 10
                    && GearCommandPanel.Latch(
                        out var values,
                        cockpitSlot,
                        gear.Status7c,
                        XenogearsCombatRules.BoosterWord(Encounter.State, gear),
                        unchecked((int)gear.Fuel),
                        unchecked((int)gear.MaxFuel),
                        gear.EngineId,
                        gear.EngineScale,
                        0,
                        0,
                        ch.Id,
                        gear.EngineResponse,
                        gear.WeightPenalty,
                        unchecked((uint)gear.Hp),
                        unchecked((uint)gear.MaxHp),
                        actor.HyperGauge,
                        _world.AdvancedDeathblows,
                        ch.Level,
                        gear.Id,
                        actor.AttackLevel)
                    && GearCommandPanel.TryBuild(values, out var panel))
                {
                    _hud.Cockpit.BeginTurn(panel);
                }
            }
            _hud.Cockpit.Set(shown, decorated, gear.Fuel, Math.Max(1, gear.MaxFuel));
        }
        else
        {
            _cockpitTurnSlot = -1;
            _cockpitTurnMounted = false;
            _hud.Cockpit.Set(false, false, 0, 1);
        }
    }

    private void SyncTargetArrows(BattleState state)
    {
        int markerMask = Encounter.MarkerMask;
        bool selectingTarget = Encounter.PlayerCanAct && markerMask != 0 && (
            (state.Controls.AttackPage && !state.FormationCommitted)
            || state.Selection.Stage == BattleSelectionStage.Targeting);
        if (!selectingTarget)
        {
            if (_arrowsBuilt)
            {
                _hud.Arrows.Enable(false);
                _arrowsBuilt = false;
            }
            return;
        }

        if (!_arrowsBuilt)
        {
            _hud.Arrows.Build(_hud.Buffer);
            _arrowsBuilt = true;
        }
        else
        {
            _hud.Arrows.Enable(true);
        }

        int current = state.Selection.Stage == BattleSelectionStage.Targeting
            ? state.Selection.Target
            : state.SelectedTarget;

        // Check whether any other valid target exists in each direction (0=right, 1=down, 2=left, 3=up).
        var cam = Playback.Camera.View();
        bool anyOther = false;
        Span<bool> dirs = stackalloc bool[4];
        if ((uint)current < BattleState.SlotCount && TryProjectSlot(current, cam, out int cx, out int cy))
        {
            int validMask = state.Selection.Stage == BattleSelectionStage.Targeting
                ? state.AbilityTargets.Mask
                : ValidEnemyMask(state);
            for (int s = 0; s < BattleState.SlotCount; s++)
            {
                if (s == current || (validMask & (1 << s)) == 0) continue;
                if (!TryProjectSlot(s, cam, out int sx, out int sy)) continue;
                anyOther = true;
                int dx = sx - cx, dy = sy - cy;
                if (dx > 4) dirs[0] = true;
                if (dy > 4) dirs[1] = true;
                if (dx < -4) dirs[2] = true;
                if (dy < -4) dirs[3] = true;
            }
        }
        if (anyOther && !dirs[0] && !dirs[1] && !dirs[2] && !dirs[3])
        {
            dirs[0] = true;
            dirs[2] = true;
        }
        for (int d = 0; d < 4; d++)
            _hud.Arrows.Show(d, dirs[d]);
    }

    private int ValidEnemyMask(BattleState state)
    {
        int mask = 0;
        for (int s = 3; s < BattleState.SlotCount; s++)
            if (Encounter.IsPlayerTarget(s)) mask |= 1 << s;
        return mask;
    }

    private bool TryProjectSlot(int slot, GteMatrix cam, out int sx, out int sy)
    {
        sx = 160; sy = 112;
        if ((uint)slot >= BattleState.SlotCount) return false;
        Playback.CameraSubjects(_cameraSubjects);
        var subj = _cameraSubjects[slot];
        int wx = subj.X, wy = subj.Y, wz = subj.Z;
        var pt = FieldProjection.Rtps(cam, (wx, wy, wz), BattleCamera.ScreenDistance, 160, 112);
        sx = pt.X; sy = pt.Y;
        return pt.Z > 0;
    }

    private void DrawTargetCursors(BattleState state, GteMatrix cam)
    {
        int mask = Encounter.MarkerMask;
        if (mask == 0) return;
        int pulse = _hud.Arrows.Enabled ? _hud.Arrows.Pulse : 0xff;
        uint topColor = (uint)(0xff | ((pulse & 0xff) << 8) | (0x30 << 16));
        uint tipColor = (uint)(0xff | (0x60 << 8) | (0x10 << 16));
        int bob = ((pulse - 0x40) >> 5) - 3;
        for (int slot = 0; slot < BattleState.SlotCount; slot++)
        {
            if ((mask & (1 << slot)) == 0) continue;
            if (!TryProjectSlot(slot, cam, out int sx, out int sy)) continue;
            int y = Math.Clamp(sy - 34 + bob, 16, 204);
            int x = Math.Clamp(sx, 12, 308);
            uint p0 = PsxMath.PackPoint(x, y + 10);
            uint p1 = PsxMath.PackPoint(x - 7, y);
            uint p2 = PsxMath.PackPoint(x + 7, y);
            _hudPackets.Add(new MenuPacket([0x30000000u | tipColor, p0, topColor, p1, topColor, p2]));
        }
    }

    private void SyncLists(BattleState state, int hudMode)
    {
        var sel = state.Selection;
        int slot = state.Cycle.Slot;
        bool showList = Encounter.PlayerCanAct
            && sel.Stage == BattleSelectionStage.List
            && (uint)slot < 3
            && state[slot].Filled;

        if (!showList)
        {
            if (_listOpen)
            {
                _hud.Lists.Hide();
                _listOpen = false;
                _listSlot = -1;
                _listRevision = -1;
            }
            return;
        }

        sel.AdvanceTick();
        bool reopen = !_listOpen || _listKind != sel.Kind || _listSlot != slot;
        bool changed = reopen || _listRevision != sel.Revision;
        if (!changed) return;

        _listOpen = true;
        _listKind = sel.Kind;
        _listSlot = slot;
        _listRevision = sel.Revision;

        var actor = state[slot];
        var ch = actor.Character;

        switch (sel.Kind)
        {
            case BattleSelectionKind.Items:
            {
                Span<int> items = stackalloc int[BattleHudLists.Places];
                Span<int> counts = stackalloc int[BattleHudLists.Places];
                for (int i = 0; i < BattleHudLists.Places; i++)
                {
                    int id = state.Items.Order[i];
                    items[i] = id;
                    counts[i] = id > 0 ? Math.Clamp(_world.Inventory.Quantity(id), 0, 99) : 0;
                }
                if (reopen)
                {
                    _hud.Lists.Window(0, 0x0e, 0x2c, 0x124, 0x2a, hudMode);
                    _hud.Lists.Window(1, 0x0e, 0x58, 0x124, 0x76, hudMode);
                    _hud.Lists.Allocate();
                    _hud.Lists.Labels();
                    _hud.Lists.Bar(0x1f, 0x60, 0xc0, 0x68, 7);
                    _hud.Lists.Strips(items, counts);
                    _hud.Lists.Show();
                }
                _hud.Lists.Select(sel.Cursor, sel.Scroll, items);
                _hud.Lists.Dots(Math.Clamp(sel.Scroll * 4, 0, 64));
                _hud.Lists.Scroll(13 * sel.Scroll);
                int cx = (sel.Cursor & 1) == 0 ? 0x26 : 0xaa;
                int cy = 0x60 + 13 * (sel.Cursor >> 1);
                _hud.Lists.Cursor(cx, cy, Math.Clamp(sel.Pointer, 0, 4));
                break;
            }
            case BattleSelectionKind.Techniques:
            {
                if (reopen)
                {
                    var bank = GetBattleBank();
                    bool mounted = actor.Mounted;
                    var records = mounted ? bank.GearAttacks(ch.Gear.Id) : bank.CharacterAttacks(ch.Id);
                    var lines = mounted
                        ? (_gearTechniqueLines ??= _disc.DirectoryFile(35, 0))
                        : (_footTechniqueLines ??= _disc.DirectoryFile(35, -1));
                    var tech = new BattleHudTechniques(
                        Character: ch.Id,
                        Mounted: mounted,
                        Learned: mounted ? ch.Abilities3 : ch.Abilities1,
                        Records: records,
                        Loadout: ch.Id,
                        Gear: ch.Gear.Id,
                        Ep: (int)ch.Ep,
                        MaxEp: (int)ch.MaxEp,
                        Ether: ch.Ether,
                        Lines: lines);
                    _hud.Lists.Window(0, 0x0e, 0x2e, 0x124, 0x6c, hudMode);
                    _hud.Lists.Window(1, 0x0e, 0x9e, 0x124, 0x3e, hudMode);
                    _hud.Lists.Allocate();
                    _hud.Lists.Labels();
                    _hud.Lists.Bar(0x1f, 0x34, 0x8c, 0x38, 6);
                    _hud.Lists.Techniques(tech);
                    _hud.Lists.ShowTechniques();
                }
                _hud.Lists.SelectTechnique(sel.Cursor, sel.Scroll);
                _hud.Lists.TechniqueDots(Math.Clamp(sel.Scroll * 16, 0, 32));
                _hud.Lists.TechniqueRows(0x10 * sel.Scroll);
                int cx = (sel.Cursor & 1) == 0 ? 0x2a : 0xae;
                int cy = 0x36 + 0x10 * (sel.Cursor >> 1);
                _hud.Lists.Cursor(cx, cy, Math.Clamp(sel.Pointer, 0, 4));
                break;
            }
            case BattleSelectionKind.Combo:
            {
                if (reopen)
                {
                    _hud.Lists.Window(0, 0x0e, 0x2c, 0x124, 0x30, hudMode);
                    _hud.Lists.Window(1, 0x0e, 0x5c, 0x124, 0x4c, hudMode);
                    _hud.Lists.Allocate();
                    _hud.Lists.Labels();
                    _hud.Lists.Combo(ch.Id, state.ComboSelection);
                }
                else
                {
                    _hud.Lists.ComboBudget(state.ComboSelection);
                }
                int cx = (sel.Cursor & 1) == 0 ? 0x2c : 0xb8;
                int cy = 0x64 + 0x10 * (sel.Cursor >> 1);
                _hud.Lists.Cursor(cx, cy, Math.Clamp(sel.Pointer, 0, 4));
                break;
            }
            case BattleSelectionKind.SpecialOptions:
            {
                if (reopen)
                {
                    var bank = GetBattleBank();
                    var records = bank.GearAttacks(ch.Gear.Id);
                    var lines = _specialOptionLines ??= _disc.DirectoryFile(35, 1);
                    var opts = new BattleHudOptions(
                        Learned: ch.Gear.SpecialOptions,
                        Disabled: actor.CommandTable,
                        Gear: ch.Gear.Id,
                        Records: records,
                        Lines: lines);
                    _hud.Lists.Window(0, 0x80, 0x4c, 0xa8, 0x4c, hudMode);
                    _hud.Lists.Window(1, 0x0e, 0x9e, 0x124, 0x3c, hudMode);
                    _hud.Lists.Allocate();
                    _hud.Lists.Labels();
                    _hud.Lists.Options(opts);
                }
                _hud.Lists.SelectOption(sel.Cursor);
                _hud.Lists.Cursor(0x8a, 0x56 + 0x10 * sel.Cursor, Math.Clamp(sel.Pointer, 0, 4));
                break;
            }
        }
    }

    private void BeginVictoryResults()
    {
        if (_resultsActive) return;
        _resultsActive = true;
        _resultsFrames = 0;
        _resultsBuilt = false;
        Encounter.PrepareResults();
        Encounter.DeliverResults();
        if (_hud.Labels != null) _hud.Labels.HideAll();
        if (_listOpen) { _hud.Lists.Hide(); _listOpen = false; }
        _hud.Arrows.Enable(false);
        BuildVictoryResultsOverlay();
    }

    private void BuildVictoryResultsOverlay()
    {
        if (_resultsBuilt) return;
        _resultsBuilt = true;
        _resultsPackets.Clear();

        var st = Encounter.State;
        var rewards = st.Rewards;

        var lines = new List<string>
        {
            $"EXP {rewards.ActiveShare,5}   GOLD {rewards.Gold,5}G",
        };
        for (int i = 0; i < 3; i++)
        {
            int cid = _world.PartyIdentity(i);
            var rec = _world.PartyRecord(i);
            if (cid is < 0 or >= 11 || rec == null) continue;
            var g = rewards.Growth[cid];
            string lvUp = g.PhysicalLevels > 0 ? $"  LV UP! (+{g.PhysicalLevels})" : "";
            lines.Add($"{ResolveBattleCharacterName(cid),-10} LV {rec.Level,2}  EXP {rec.PhysicalExp,7}{lvUp}");
        }
        if (rewards.Items.Count > 0)
        {
            var menuText = MenuText.For(_disc);
            var sb = new StringBuilder("ITEM: ");
            for (int i = 0; i < rewards.Items.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                int itemId = rewards.Items[i].Item;
                string itemName = $"#{itemId}";
                var raw = menuText.ItemName(itemId);
                if (raw is { Length: > 0 })
                {
                    var decoded = new StringBuilder();
                    for (int pos = 0; pos < raw.Length; pos++)
                    {
                        byte b = raw[pos];
                        if (b <= 3) break;
                        if (b >= _hudSource.Font.Lead && pos + 1 < raw.Length)
                            decoded.Append(char.ConvertFromUtf32(XenoText.WidePlane + (b - _hudSource.Font.Lead) * 256 + raw[++pos]));
                        else if (b >= _hudSource.Font.Base && b <= _hudSource.Font.Highest)
                            decoded.Append(XenoText.Character(b));
                    }
                    if (decoded.Length > 0) itemName = decoded.ToString().Trim();
                }
                sb.Append($"{itemName} x{rewards.Items[i].Quantity}");
            }
            lines.Add(sb.ToString());
        }

        int lineCount = Math.Min(lines.Count, 6);
        int winX = 0x18, winY = 0x48, winW = 0x110, winH = 0x16 + lineCount * 0x10;
        var frame = new BattleWindowFrame(_hudSource.Glyphs);
        _resultsPackets.Add(MenuPacket.FlatQuad(
            [(winX + 4, winY + 4), (winX + winW - 4, winY + 4), (winX + 4, winY + winH - 4), (winX + winW - 4, winY + winH - 4)],
            0x281010, semi: true));
        foreach (var pkt in frame.Build(winX, winY, winW, winH, 2))
            _resultsPackets.Add(pkt);

        const int stripX = 0x380, stripY = 0x100, words = 0x3c, rows = LabelRaster.Rows;
        int page = MenuPacket.Page(0, 0, stripX, stripY);
        var strip = new ushort[words * rows];
        for (int i = 0; i < lineCount; i++)
        {
            Array.Clear(strip);
            byte[] encoded = XenoText.Encode(lines[i], _hudSource.Font.Lead);
            int len = encoded.Length > 0 && encoded[^1] == 0 ? encoded.Length - 1 : encoded.Length;
            int width = LabelRaster.Render(_hudSource.Font, encoded.AsSpan(0, len), _disc, strip, words, 0, words * 4 - 8) & 0xff;
            int v = i * 16;
            Vram.Write(stripX, stripY + v, words, rows, strip);
            int tx = winX + 12;
            int ty = winY + 10 + i * 16;
            _resultsPackets.Add(MenuPacket.TexturedQuad(
                [(tx, ty), (tx + width, ty), (tx, ty + rows), (tx + width, ty + rows)],
                [(0, v), (width, v), (0, v + rows), (width, v + rows)],
                BattleHudLabels.EvenClut, page, 0x808080, semi: false, raw: true));
        }
    }

    private bool StepVictoryResults()
    {
        if (!_resultsActive) return false;
        _resultsFrames++;
        Playback.Frame();
        SyncScene();
        _vramPictures.Flush();

        _hudWrites.Flush(_hudPresenter);
        _hudPresenter.Present(_resultsPackets);
        _mount.Field.AdvancePresentation();
        _mount.Field.CommitPresentationFrame();

        if (_resultsFrames >= 15 && (_pressedPad & 0x60) != 0)
        {
            Encounter.FinalizeResults();
            FinishBattle();
        }
        return true;
    }
}
