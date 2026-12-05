// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Xeno.Combat;

/// <summary>A combatant's sprite record as the hit display reads it (800c3eb0 + 8c8ch + slot * 4): its position words +0 / +4 /
/// +8 (16.16) and +ach bit 2, the side its number drifts to.</summary>
public readonly record struct HitBody(int X, int Y, int Z, bool Side);

/// <summary>The update routine a hit number runs (the object's +8): 800bdc78 drifting, 800bdc14 holding, 800bdb74 fading,
/// 800bdb08 the Miss fade.</summary>
public enum HitStage : byte { Drift, Hold, Fade, Miss }

/// <summary>One hit number: the object 800bd3ac creates (8001d1d8, 1b0h bytes).</summary>
public struct BattleDamagePopup
{
    public int Kind, Amount, Age;
    public long Serial;
    /// <summary>The object's place in the kernel's lists (newer objects run and draw first).</summary>
    public long Order;
    /// <summary>+48 / +4c / +50: the place (16.16), copied from the sprite record.</summary>
    public int X, Y, Z;
    /// <summary>+7c: the sprite's +ach bit 2.</summary>
    public bool Side;
    /// <summary>+80..+83: the packets' colour and GPU code (2dh raw, 2ch shaded, 2eh shaded and semi-transparent).</summary>
    public byte Red, Green, Blue, Code;
    /// <summary>+88: the frames left in the stage.</summary>
    public int Timer;
    public HitStage Stage;
    public bool Active;
    /// <summary>The kernel's count window the object was made in (8001cc18 with 800591ac set), 0 if none.</summary>
    public int CountWindow;
}

/// <summary>A drifting copy of the total (800be330: 130h bytes, update 800be11c, draw 800be1c4).</summary>
public struct BattleTotalCopy
{
    public int Value, Life, Step, Scale;
    public ushort Angle;
    public byte Red, Green, Blue;
    public long Order;
    public bool Active;
    public int CountWindow;
}

/// <summary>
/// The battle's hit numbers and its "total damage", objects of the executable's object system the battle overlay creates
/// (800bd2e4 -> 800bd1fc -> 800bd3ac) and the battle frame runs (800be790: the draw list 8001c9f8, then the update list
/// 8001c964, newest object first). <see cref="BattleHitDrawing"/> draws them.
/// <list type="bullet">
/// <item>800bd3ac(sprite, amount, kind): with an action driver (800c3610) the total object is made (800bde58), every number on
/// the same sprite ends (800bd3fc..800bd418), and a new number starts at the sprite's place with timer 8 and colour 80h
/// grey raw (code 2dh); kinds 2 (green), 3 (magenta), 5 (red), 11 (blue) are shaded (2ch); kind 4 (Miss) runs 800bdb08 with
/// timer 40h, semi-transparent (2eh).</item>
/// <item>800bdc78: 0ch to the side each frame (+ when +ach bit 2), until the timer runs out (9 frames), then 800bdc14 holds
/// 17 frames and turns semi-transparent; 800bdb74 fades: red - 8, green and blue = the new red - 8 (each kept to 0..ffh), the
/// number ends when its timer runs out or it is black. 800bdb08: each colour - 2 (wrapping) for 41h frames.</item>
/// <item>Each update first runs 800bdf1c: once the shown total (800c3d38, the last displayed slot's record total) differs from
/// the one built (800d3680), the total is rebuilt in its kind's colour (800d3630) and a drifting copy of it starts
/// (800be330: 20h frames, its angle step from the kernel random, -((r &amp; 3) - 2) * 8 or 6 for 0; angle + step, scale +
/// 330h and colours - 4 a frame).</item>
/// </list>
/// The total object ends with the action driver (800b8f64 -> 800be0dc) and is not made while the turn-end popup runs
/// (800c3780, 800be538).
/// </summary>
public sealed class BattleDamageDisplays : Xeno.Battle.IKernelUpdateObjects
{
    private readonly BattleDamagePopup[] _popups = new BattleDamagePopup[BattleState.SlotCount];
    private readonly List<BattleTotalCopy> _copies = new();
    private long _order;
    public ushort ActiveMask { get; private set; }
    public ref readonly BattleDamagePopup this[int slot] => ref _popups[slot];
    public IReadOnlyList<BattleTotalCopy> Copies => _copies;

    /// <summary>800d2d68 != 0: the total object is in the lists; its order, and whether its digits were built (+64).</summary>
    public bool TotalShown { get; private set; }
    bool Xeno.Battle.IKernelUpdateObjects.HoldsAllowedTask => TotalShown;
    public long TotalOrder { get; private set; }
    public bool TotalBuilt { get; private set; }
    /// <summary>800c3d38 / 800d3630: the total and kind 800bd1fc set last; 800d3680 the one built (-1 none).</summary>
    public int TotalValue, TotalKind = 0xff;
    public int TotalLast { get; private set; } = -1;
    /// <summary>The value and colour the total's digits were built from (+60..+62).</summary>
    public int TotalBuiltValue { get; private set; }
    public (byte Red, byte Green, byte Blue) TotalColour { get; private set; }
    /// <summary>800c3780: the turn-end popup runs (no total object, no rebuild).</summary>
    public bool Suppressed;
    /// <summary>The kernel random (8003fa38) the copies' angle steps come from.</summary>
    public Func<int>? Random;
    /// <summary>The kernel's open task-count window (800591ac; 0 closed): numbers and copies made in it count in 80059464 until
    /// they end (the total object, 800d2d68, is the one 800bf720 allows).</summary>
    public Func<int>? CountWindow;
    /// <summary>8001cc18 / 8001ce04: allocation and free change the one kernel counter, even across a reset.</summary>
    public Action<int>? CountChange;
    private int _totalCountWindow;
    private int AllocateCount() { int window = CountWindow?.Invoke() ?? 0; if (window != 0) CountChange?.Invoke(1); return window; }
    private void FreeCount(int window) { if (window != 0) CountChange?.Invoke(-1); }
    /// <summary>The kernel update list's next place (<see cref="Xeno.Battle.BattleEffectVm.NextSerial"/>): the numbers, the total and
    /// its copies are objects of the list the effect tasks are in (8001d1d8 -> 8001cc18). Null: the display's own count.</summary>
    public Func<long>? Serial;
    /// <summary>The battle frame's update pass runs the objects (<see cref="Xeno.Battle.BattleEffectVm.Objects"/>), so the
    /// encounter's tick does not (<see cref="AdvanceTick"/>).</summary>
    public bool InFramePass;
    private long NextOrder() => Serial?.Invoke() ?? ++_order;

    /// <summary>The numbers and copies still alive that window <paramref name="window"/> counted.</summary>
    public int Counted(int window)
    {
        if (window == 0) return 0;
        int count = 0;
        for (int slot = 0; slot < BattleState.SlotCount; slot++) if ((ActiveMask & (1 << slot)) != 0 && _popups[slot].CountWindow == window) count++;
        foreach (var copy in _copies) if (copy.CountWindow == window) count++;
        return count;
    }

    /// <summary>800bd3ac: a number on <paramref name="slot"/>'s sprite; <paramref name="driver"/>: an action driver (800c3610)
    /// runs, so the total object is made (800bde58).</summary>
    public bool Begin(int slot, int kind, int amount, HitBody body, bool driver = true)
    {
        if ((uint)slot >= BattleState.SlotCount || (uint)kind > 11 || (uint)amount >= 65535) return false;
        if (driver) MakeTotal();
        ref var popup = ref _popups[slot]; long serial = checked(popup.Serial + 1);
        if (popup.Active) FreeCount(popup.CountWindow);
        popup = new() { Kind = kind, Amount = amount, Serial = serial, Order = NextOrder(), X = body.X, Y = body.Y, Z = body.Z, Side = body.Side, Red = 0x80, Green = 0x80, Blue = 0x80, Code = 0x2d, Timer = 8, Stage = HitStage.Drift, Active = true, CountWindow = AllocateCount() };
        switch (kind)
        {
            case 2: popup.Red = popup.Blue = 0; popup.Code = 0x2c; break;
            case 3: popup.Green = 0; popup.Code = 0x2c; break;
            case 4: popup.Timer = 0x40; popup.Code = 0x2e; popup.Stage = HitStage.Miss; break;
            case 5: popup.Green = popup.Blue = 0; popup.Code = 0x2c; break;
            case 11: popup.Red = popup.Green = 0; popup.Code = 0x2c; break;
        }
        ActiveMask |= (ushort)(1 << slot); return true;
    }
    public bool Cancel(int slot, long serial)
    {
        if ((uint)slot >= BattleState.SlotCount || !_popups[slot].Active || _popups[slot].Serial != serial) return false;
        FreeCount(_popups[slot].CountWindow); _popups[slot].Active = false; ActiveMask &= (ushort)~(1 << slot); return true;
    }

    /// <summary>800bde58: the total object (800d30ec) joins the lists with nothing built, 800d3680 = -1.</summary>
    private void MakeTotal()
    {
        if (TotalShown || Suppressed) return;
        _totalCountWindow = AllocateCount(); TotalShown = true; TotalOrder = NextOrder(); TotalBuilt = false; TotalLast = -1;
    }

    /// <summary>800be0dc -> 800bdcf8: the total object leaves the lists (800d2d68 = 0).</summary>
    public void EndTotal()
    {
        if (!TotalShown) return;
        FreeCount(_totalCountWindow); _totalCountWindow = 0; TotalShown = false;
    }

    /// <summary>800bd2e4: the current record's results in slot order (800bd1fc: a slot with a kind, an amount other than ffffh
    /// and a sprite record; a type-7 packet hides the attacker's own number from then on), each first setting the shown total
    /// and its kind (800c3d38 / 800d3630) from the record. Only actual result packets are inspected.</summary>
    public ushort Dispatch(BattleState battle, int attacker, ReadOnlySpan<DamagePacket> packets, Func<int, HitBody?> body, bool driver = true)
    {
        if ((uint)attacker >= BattleState.SlotCount || packets.Length != BattleState.SlotCount) throw new ArgumentException("Invalid hit-display batch.");
        ushort emitted = 0; bool special = false;
        for (int slot = 0; slot < BattleState.SlotCount; slot++)
        {
            ref readonly var packet = ref packets[slot]; if (packet.Type == 7) special = true;
            var actor = battle[slot]; if (!actor.Filled || packet.Type == -1 || packet.Amount == 65535 || attacker == slot && special) continue;
            if (body(slot) is not { } place) continue;
            TotalValue = packet.Total & 0xffff; TotalKind = packet.TotalKind & 0xff;
            if (!Begin(slot, packet.Type, checked((int)packet.Amount), place, driver)) throw new ArgumentException("An unconverted damage packet reached its presenter.");
            emitted |= (ushort)(1 << slot);
        }
        return emitted;
    }

    /// <summary>The colour 800bdf78..800be014 / 800be3b8..800be430 give a total of <paramref name="kind"/>: 3 magenta, 2 green,
    /// 11 blue, otherwise grey.</summary>
    public static (byte Red, byte Green, byte Blue) TotalColourOf(int kind) => kind switch { 3 => (0x80, 0, 0x80), 2 => (0, 0x80, 0), 11 => (0, 0, 0x80), _ => (0x80, 0x80, 0x80) };

    /// <summary>800bdf1c, at the start of every number's update.</summary>
    private void Rebuild()
    {
        if (!TotalShown || Suppressed || TotalValue == TotalLast) return;
        TotalLast = TotalValue;
        // 800be330(the new total): a drifting copy.
        int r = Random?.Invoke() ?? throw new InvalidOperationException("The total's drifting copy draws the kernel random (8003fa38), which the hit display was not given.");
        int step = -((r & 3) - 2) * 8; if (step == 0) step = 6;
        var colour = TotalColourOf(TotalKind);
        _copies.Add(new() { Value = TotalValue, Life = 0x20, Step = step, Scale = 0x2000, Red = colour.Red, Green = colour.Green, Blue = colour.Blue, Order = NextOrder(), Active = true, CountWindow = AllocateCount() });
        TotalBuilt = true; TotalBuiltValue = TotalValue; TotalColour = colour;
    }

    /// <summary>One pass of the update list (8001c964) over the display's own objects, newest first (the encounter's tick when no
    /// battle frame pass runs them, and the oracle checks).</summary>
    public void AdvanceTick()
    {
        var serials = new List<long>(); Collect(serials);
        serials.Sort(static (a, b) => b.CompareTo(a));
        foreach (long serial in serials) Update(serial);
        EndPass();
    }

    /// <summary>The numbers and copies in the update list now (the total object's own update draws nothing).</summary>
    public void Collect(List<long> serials)
    {
        for (int slot = 0; slot < BattleState.SlotCount; slot++) if ((ActiveMask & (1 << slot)) != 0) serials.Add(_popups[slot].Order);
        foreach (var copy in _copies) if (copy.Active) serials.Add(copy.Order);
    }

    /// <summary>The object's update: a number's stage routine (each starting with 800bdf1c), a copy's 800be11c.</summary>
    public void Update(long serial)
    {
        for (int slot = 0; slot < BattleState.SlotCount; slot++)
            if ((ActiveMask & (1 << slot)) != 0 && _popups[slot].Order == serial) { UpdateNumber(slot); return; }
        for (int i = 0; i < _copies.Count; i++)
            if (_copies[i].Active && _copies[i].Order == serial) { UpdateCopy(i); return; }
    }

    /// <summary>Copies that ended leave the list.</summary>
    public void EndPass() => _copies.RemoveAll(static c => !c.Active);

    private void UpdateNumber(int slot)
    {
        ref var popup = ref _popups[slot]; popup.Age++;
        Rebuild();
        switch (popup.Stage)
        {
            case HitStage.Drift:
                popup.X += popup.Side ? 0xc0000 : -0xc0000;
                if (--popup.Timer < 0) { popup.Timer = 16; popup.Stage = HitStage.Hold; }
                break;
            case HitStage.Hold:
                if (--popup.Timer < 0) { popup.Timer = 16; popup.Code = (byte)((popup.Code | 2) & ~1); popup.Stage = HitStage.Fade; }
                break;
            case HitStage.Fade:
                popup.Red = Clamp(popup.Red - 8); popup.Green = Clamp(popup.Red - 8); popup.Blue = Clamp(popup.Red - 8);
                if (--popup.Timer < 0 || (popup.Red | popup.Green | popup.Blue) == 0) popup.Active = false;
                break;
            case HitStage.Miss:
                popup.Red = unchecked((byte)(popup.Red - 2)); popup.Green = unchecked((byte)(popup.Green - 2)); popup.Blue = unchecked((byte)(popup.Blue - 2));
                if (--popup.Timer < 0) popup.Active = false;
                break;
        }
        if (!popup.Active) { FreeCount(popup.CountWindow); ActiveMask &= (ushort)~(1 << slot); }
    }

    /// <summary>800be11c: angle + step, scale + 330h, colours - 4; the copy ends after 20h frames.</summary>
    private void UpdateCopy(int i)
    {
        var copy = _copies[i];
        copy.Angle = unchecked((ushort)(copy.Angle + copy.Step)); copy.Scale += 0x330;
        copy.Red = Clamp(copy.Red - 4); copy.Green = Clamp(copy.Green - 4); copy.Blue = Clamp(copy.Blue - 4);
        if (--copy.Life == 0) { copy.Active = false; FreeCount(copy.CountWindow); }
        _copies[i] = copy;
    }

    /// <summary>80021ad8(c, d): c + d kept to 0..ffh.</summary>
    private static byte Clamp(int value) => PsxMath.ClipByte(value);
}
