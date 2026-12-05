// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Xeno.Battle;

namespace Xeno.Tests.GearVm;

/// <summary>The battle state of a retail case: the globals retail_setups_battle.py seeded (case key "memory") are read as the
/// battle overlay does; the globals retail wrote (key "recorded") check what the C# handler asked the host to do.</summary>
internal sealed partial class GearCaseHost
{
    private const uint Other = 0x80182000, OtherSkeleton = 0x80183000, Arena = 0x80184000;
    private GearController? _other;

    private byte[]? Block(string key, uint address, int length, out int offset)
    {
        // Blocks are written in order, a later one over an earlier: the last block holding the range wins.
        offset = 0; byte[]? found = null;
        if (!Item.TryGetProperty(key, out var map)) return null;
        foreach (var entry in map.EnumerateObject())
        {
            uint start = uint.Parse(entry.Name, NumberStyles.HexNumber); var data = Convert.FromHexString(entry.Value.GetString()!);
            if (address >= start && address + length <= start + data.Length) { offset = (int)(address - start); found = data; }
        }
        return found;
    }
    private int ReadFrom(string key, string what, uint address, int length)
    {
        var data = Block(key, address, length, out int at) ?? throw new GearProgramException($"case memory {address:x8} was not {what}");
        int value = 0; for (int b = 0; b < length; b++) value |= data[at + b] << (8 * b);
        return value;
    }
    private int Read(uint address, int length) => ReadFrom("memory", "seeded", address, length);
    private int Written(uint address, int length) => ReadFrom("recorded", "recorded", address, length);
    private void Expect(string what, int mine, int retail) { if (mine != retail) throw new GearProgramException($"case: {what} {mine:x} != retail {retail:x}"); }

    public int Pending() => Read(0x80059464, 4) - (Read(0x800d2d68, 4) != 0 ? 1 : 0);
    public void EndAction(int slot)
    {
        Expect("80059464", 0, Written(0x80059464, 4)); Expect("800591ac", 0, Written(0x800591ac, 1));
        Expect($"action record {slot} +34", 1, Written((uint)(0x80186000 + slot * 0x38 + 0x34), 1));
    }
    public int Targets => Read(0x800c3e30, 2);
    public int ActingGear => Read(0x800c3d40, 2);
    public GearController? Gear(int slot)
    {
        if ((uint)Read((uint)(0x800d3368 + slot * 4), 4) != Other) return null;
        if (_other != null) return _other;
        int count = Read(OtherSkeleton + 0xa, 2);
        var skeleton = new GearSkeleton(count);
        Block("memory", OtherSkeleton, count * GearSkeleton.RecordSize, out int at)!.AsSpan(at, count * GearSkeleton.RecordSize).CopyTo(skeleton.Records);
        _other = new GearController { Skeleton = skeleton, Name = "other" };
        Block("memory", Other, GearController.RecordSize, out at)!.AsSpan(at, GearController.RecordSize).CopyTo(_other.Record);
        return _other;
    }
    public (int X, int Y, int Z) Home(int slot) { uint a = (uint)(0x800c3eb0 + slot * 0x1c); return (Read(a + 0xe, 2), Read(a + 0x12, 2), Read(a + 0x10, 2)); }
    public int Station(int slot) => Read((uint)(0x800c3eb4 + slot * 0x1c), 1);
    public int StationFlag(int slot) => Read((uint)(0x800d301c + (Read((uint)(0x800c3eb4 + slot * 0x1c), 1) + 0x18) * 4), 1);
    public int ActionResult(int slot) => Read((uint)(0x800c4000 + (Read(0x800c360c, 4) - 1) * 0x48 + slot), 1);
    public int NextActionKind(int kind)
    {
        // 800aa7dc: the kind byte +2f of records from `kind` on, past f7; ff reads as fe.
        for (uint at = (uint)(0x800c402f + kind * 0x48); ; at += 0x48) { int value = Read(at, 1); if (value != 0xf7) return value == 0xff ? 0xfe : value; }
    }
    public bool JumpFlag => Read(0x800d36b8, 1) != 0;
    public int SlotMask => Read(0x800c48e8, 2);
    public void HitCue() { if (Read(0x800c3610, 4) != 0) throw new GearProgramException("case: 800bd2e4 is not modelled"); }
    public int ArenaWord(int offset) => Read((uint)(Arena + offset), 2);
    public int AbilityResource { get => Read(0x800d39e4, 2); set => Expect("800d39e4", value & 0xffff, Written(0x800d39e4, 2)); }
    public void RequestAbility(int id) { Expect("800591b4", id & 0xffff, Written(0x800591b4, 2)); Expect("800591b1", 0, Written(0x800591b1, 1)); }
    public bool AbilityCast => Read(0x800591b1, 1) != 0;
    public void ProgramEnded()
    {
        Expect("800d2d4c", (Read(0x800d2d4c, 2) + 1) & 0xffff, Written(0x800d2d4c, 2));
        Expect("800d36bc", (Read(0x800d36bc, 2) + 1) & 0xffff, Written(0x800d36bc, 2));
    }
}
