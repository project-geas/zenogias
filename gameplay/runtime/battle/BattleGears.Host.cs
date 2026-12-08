// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Combat;

namespace Xeno.Battle;

/// <summary>The battle's answers to the Gear interpreter (IGearHost battle members), from the one battle state.</summary>
public sealed partial class BattleGears
{
    /// <summary>800bf6f8: the shared kernel count 80059464 minus the total object's presence (800d2d68 != 0).</summary>
    public int Pending() => (Effects ?? throw new GearProgramException("Gear 800bf6f8: the effect interpreter's task count (80059464) is not connected.")).PendingTasks;
    /// <summary>02/03 with +35 -> 800ab1d8: the count closes (80059464 = 800591ac = 0), then 80080c6c(slot): the slot's
    /// action is over; the playback of the acting combatant completes.</summary>
    public void EndAction(int slot) { Effects?.CloseTaskCount(); ActionDone(slot); }
    /// <summary>800d3368[slot] (20h entries; slots past the combatants hold no Gear here).</summary>
    public GearController? Gear(int slot) => (uint)slot < (uint)Controllers.Length ? Controllers[slot] : throw new GearProgramException($"Gear slot {slot} is outside the battle's controllers (800d3368, 20h).");
    /// <summary>800ab8ac..800ab8d8: the first empty slot from 13h below 1fh.</summary>
    public int AddGear(GearController clone)
    {
        for (int slot = 0x13; slot < 0x1f; slot++)
            if (Controllers[slot] == null) { Controllers[slot] = clone; Rigs[slot] = Rigs[clone.U8(0x21)]; return slot; }
        throw new GearProgramException($"Gear {clone.Name}: no free clone slot 13h..1eh (800ab8d8 runs on with slot 1fh).");
    }
    public void RemoveGear(int slot)
    {
        Controllers[slot] = null; if (slot >= 0x13) Rigs[slot] = null;
        SetUpBlocks[slot]?.Release(Heap); SetUpBlocks[slot] = null;
    }
    /// <summary>800ae824 -> 800a3484 with an index at or past +10c: the halfword -1 at +110 + 70h * index, an address in the
    /// heap past the emitter block (800aa6e0's, 70h * +10c bytes), stored into whatever <see cref="Heap"/> holds there (the
    /// set-up's next blocks: the screen slots, the moved model, ...). A clone (800ab8e0) shares its owner's +110 and +20.</summary>
    public void StopEmitterPast(GearController c, int index)
    {
        string writer = $"Gear {c.Name}: timeline emitter {index} of {c.Emitters.Length} (800ae824 -> 800a3484: -1 at +110 + 70h * {index})";
        var blocks = SetUpBlocks[c.Slot] ?? throw new GearProgramException($"{writer}: the set-up's heap blocks of slot {c.Slot} are not modelled.");
        int emitters = blocks.Blocks.FindIndex(b => b.Role == "emitters");
        if (emitters < 0) throw new GearProgramException($"{writer}: the Gear has no emitter block (+10c 0: 800aa6e0 leaves +110 as the controller block held it, which is not modelled).");
        try { Heap.WriteHalf(blocks.Blocks[emitters].Address + 0x70u * (uint)index, 0xffff, writer); }
        catch (KernelHeapUnknownException e) { throw new GearProgramException(e.Message); }
    }

    /// <summary>800c3e30: the target mask of the action being started.</summary>
    public int Targets => Target;
    /// <summary>800c3d40: the slot whose Gear the last start named.</summary>
    public int ActingGear { get; private set; }
    /// <summary>800c3eb0 + slot*1ch (+0e x, +12 y, +10 z): the combatant's home in retail units.</summary>
    public (int X, int Y, int Z) Home(int slot)
    {
        if ((uint)slot >= BattleState.SlotCount)
        {
            // Past the eleven combatants the table's bytes are the action records (800c3fe8..): what retail reads there.
            try { var bytes = _encounter.State.Records.Home(slot, $"The home of slot {slot:x} (800c3eb0 + {slot:x} * 1ch)"); return ((short)bytes.X, (short)bytes.Y, (short)bytes.Z); }
            catch (InvalidOperationException error) { throw new GearProgramException(error.Message); }
        }
        var home = _encounter.State[slot].Home;
        return ((int)Math.Round(home.X * 64), (int)Math.Round(-home.Y * 64), (int)Math.Round(home.Z * 64));
    }
    /// <summary>800bf6cc: the action's hit display; the battle's receipt carries the damage, the interface shows it.</summary>
    public void HitCue() { Hits++; HitDisplay?.Invoke(); }
    public void ClearCameraSkip() { if (_encounter.State.Program.GearVmCameraSkip) _encounter.State.CameraSkip = 0; }
    public bool TakeCameraSkip()
    {
        var state = _encounter.State;
        if (!state.Program.GearVmCameraSkip || state.CameraSkip == 0) return false;
        state.CameraSkip = 0; return true;
    }
    /// <summary>800c4000 + (800c360c - 1) * 48h + slot: the current record's result byte for the slot (the playback's).</summary>
    public int ActionResult(int slot) => (Results ?? throw new GearProgramException("The Gear host has no action records (800c4000) connected."))(slot);
    /// <summary>The playback's answers: the result byte of the current record for a slot, and the hit display (800bd2e4).</summary>
    public Func<int, int>? Results;
    /// <summary>800aa7dc(record): the kind byte of the first action record from <paramref name="record"/> that is not f7h
    /// (ffh read as feh), from the playback's action records.</summary>
    public int NextActionKind(int record) => (RecordKind ?? throw new GearProgramException("The Gear host has no action records (800c3eb0) connected.")) (record);
    public Func<int, int>? RecordKind;
    public Action? HitDisplay;
    public int Hits { get; private set; }

    /// <summary>04 800ab1fc: the bundle file is read whole at once (the runtime's disc reads are synchronous).</summary>
    public object LoadBundle(int index, int argument) => GearBundle.Load(_disc, Overlay, index, argument);
    /// <summary>800286cc: no read is ever in flight.</summary>
    public bool DiscBusy() => false;
    public bool BundlePrepared(GearController controller) => controller.Bundle is GearBundle { Prepared: true };
    /// <summary>05 800ab2c4..800ab41c: the bundle's drawing resources go to the presentation (VRAM uploads 8002dde4 /
    /// 80022224, the sound set 80038428), which says whether it registered the set (+63).</summary>
    public void PrepareBundle(GearController controller)
    {
        var bundle = controller.Bundle as GearBundle ?? throw new GearProgramException($"Gear {controller.Name}: 05 prepares a bundle that is not one.");
        bundle.Prepared = true;
        // 800ab3e4..800ab414: the bundle's drawing bank (+b4 entry 0) becomes frame set 8005a474.
        // 80022224 also notes the module the set names (800591b3), which the battle frame loads (800beb04); the record takes
        // origin (380h, 100h) and CLUT (0, 1d0h).
        if (bundle.Drawing is { Length: > 0 } drawing && drawing[0].Length > 0)
        {
            var effects = Effects ?? throw new GearProgramException($"Gear {controller.Name}: 05 binds frame set 8005a474 without the effect interpreter.");
            effects.BoundSet = new Xeno.Disc.SpriteBank(drawing[0]); effects.NoteAttach(effects.BoundSet);
            effects.FrameSetRecord.Origin = (0x380, 0x100); effects.FrameSetRecord.Clut = (0, 0x1d0);
        }
        bundle.SoundsRegistered = BundlePresentation?.Invoke(controller.Slot, bundle) ?? false;
        controller.Set8(0x63, bundle.SoundsRegistered ? 1 : 0);
    }
    /// <summary>06 800b0060: the bundle's sound set is unregistered when +63 (8003852c), the buffer freed.</summary>
    public void ReleaseBundle(GearController controller)
    {
        if (controller.Bundle is GearBundle bundle && controller.U8(0x63) != 0) BundleRelease?.Invoke(controller.Slot, bundle);
    }
    /// <summary>800d39e4: the battle's one prepared ability resource (<see cref="BattleState.PreparedAbility"/>).</summary>
    public int AbilityResource { get => _encounter.State.PreparedAbility; set => _encounter.State.PreparedAbility = value; }
    /// <summary>800591b4: the resource a 73 asked the battle frame to load and cast (0 = none); 800591b1: it was.</summary>
    public int AbilityRequest { get; set; }
    public bool AbilityCast { get; set; }
    /// <summary>73 800b8054.</summary>
    public void RequestAbility(int id) { AbilityRequest = id & 0xffff; AbilityCast = false; }
    /// <summary>800b136c (from 800ba4e0, which the action driver's end 800b8ebc and the turn's end 800721e4 call, and from
    /// the battle frame once the Gears' models are set up, 800beac8): while a combatant Gear's +38 is set or the action's
    /// tasks are pending (800bf6f8) the battle frames run (800be790); then every combatant Gear's bundle is given back
    /// (800b0060, controllers 800d3368[0..0ah]). False while it still waits.</summary>
    public bool ReleaseBundles()
    {
        for (int slot = 0; slot < 0xb; slot++) if (Controllers[slot] is { } c && c.U8(0x38) != 0) return false;
        if (Pending() != 0) return false;
        for (int slot = 0; slot < 0xb; slot++) if (Controllers[slot] is { } c) Vm.FreeBundle(c);
        return true;
    }
    /// <summary>The presentation's side of 05 (returns whether the sound set was registered) and 06.</summary>
    public Func<int, GearBundle, bool>? BundlePresentation;
    public Action<int, GearBundle>? BundleRelease;

    /// <summary>800af518: below 40h the rig's poses, 40h..fdh the prepared bundle's (+18).</summary>
    public byte[] Pose(GearController controller, int pose, out bool held)
    {
        held = false;
        if (pose < 0x40) return GearVm.RigPose(controller, pose);
        if (pose < 0xfe) return (controller.Bundle as GearBundle ?? throw new GearProgramException($"Gear {controller.Name}: pose {pose:x2} from the bundle (+18) with none loaded.")).Pose(pose);
        if (pose == 0xff) Stance(controller);
        int stance = controller.U8(0x2a);
        held = (stance & 0x80) != 0;
        return GearVm.RigPose(controller, stance & 0x7f);
    }

    /// <summary>800af518 for ffh: the stance +2a from the combatant's state (8009c050: bit 0 status 7c bit 400h, bit 1 HP
    /// below an eighth of the maximum unless entity +36 bit 0, bit 2 attack level 4): bit 2 with +4a bit 100h stance
    /// 1bh; else bit 1 with +4a bit 80h stance 6; else without +4a bit 400h stance 1 (otherwise +2a stays); bit 0 marks it
    /// held (bit 80h).</summary>
    private void Stance(GearController controller)
    {
        var who = _encounter.State[controller.Slot];
        // 8009c0a0..8009c0c0: bit 1 when the Gear's HP (entity +a4 +60) is below its maximum (+64) >> 3 and the entity's
        // halfword +36 (the character record's, 8009c0ac) has bit 0 clear.
        bool low = (ulong)who.Hp < (ulong)who.MaxHp >> 3 && (who.Character.Status36 & 1) == 0;
        int status = ((who.Status7c & 0x400) != 0 ? 1 : 0) | (low ? 2 : 0) | (who.AttackLevel == 4 ? 4 : 0);
        int flags = controller.U16(0x4a), stance = -1;
        if ((status & 4) != 0 && (flags & 0x100) != 0) stance = 0x1b;   // 800af574: bnez with 1bh in its delay slot
        else if ((status & 2) != 0 && (flags & 0x80) != 0) stance = 6;
        else if ((flags & 0x400) == 0) stance = 1;
        if (stance >= 0) controller.Set8(0x2a, stance);
        if ((status & 1) != 0) controller.Set8(0x2a, controller.U8(0x2a) | 0x80);
    }

    /// <summary>800d36b8: the battle-entry mode (8005954c via 800b8098); 33 jumps while it is nonzero.</summary>
    public int EntryMode { get; set; }
    public bool JumpFlag => EntryMode != 0;
    /// <summary>800c48e8: the slots the last commit found defeated (80085618), the battle state's <see cref="BattleState.DefeatedMask"/>.</summary>
    public int SlotMask => _encounter.State.DefeatedMask & 0xffff;

    /// <summary>800c3eb4 + slot*1ch: the combatant's row byte (60: its rectangle at arena +100).</summary>
    public int Station(int slot) => _encounter.State[slot].Row & 0xff;
    /// <summary>800885d0(slot): the count byte of formation row (row byte + 18h) (800d301c + index*4).</summary>
    public int StationFlag(int slot)
    {
        int index = (_encounter.State[slot].Row & 0xff) + 0x18;
        var formations = _encounter.State.Formations;
        if ((uint)index >= (uint)formations.Length) throw new GearProgramException($"Gear 61: slot {slot}'s row byte names formation row {index:x}, past 800d301c's {formations.Length}.");
        return formations[index].Count & 0xff;
    }

    /// <summary>800d2d4c: the programs that ended through 74 this battle (800bf998).</summary>
    public int ProgramsEnded { get; private set; }
    /// <summary>74 -> 800bf998: 800d2d4c and the effect interpreter's Gear signals 800d36bc count up (effect sub 50 takes
    /// one); when 800d2d4c reaches 2 slot 0bh's controller is released (800a9ff0).</summary>
    public void ProgramEnded()
    {
        ProgramsEnded = (short)(ProgramsEnded + 1);
        if (Effects != null) Effects.GearSignals = (short)(Effects.GearSignals + 1);
        else throw new GearProgramException("Gear 74 (800bf998): the effect interpreter (800d36bc) is not connected.");
        if (ProgramsEnded == 2) Vm.Release(0xb);
    }
    /// <summary>07 -> 8002a498(0): the CD stream's stop (80050e34 = 1, 80050e38 = 0, the read cancelled through 8004c338
    /// while one runs, 80050e4c); the runtime's battles stream nothing from the CD, so there is nothing to stop.</summary>
    public void StopEffectSounds() { }
}
