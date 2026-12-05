// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;

namespace Xeno.Battle;

/// <summary>
/// One Gear controller: the record the Gear action/animation interpreter (battle overlay 800aad54, field mecha module
/// 801e39f0) runs a program on. Battle controllers live at 800d3368[slot]; field rigs own one each. The scalar fields
/// are kept byte for byte in <see cref="Record"/> so each handler reads and writes the offsets retail does and the
/// sandbox comparison checks the same bytes; pointer fields are held beside it as references or program offsets.
/// <list type="bullet">
/// <item>+04 skeleton (<see cref="Skeleton"/>); +08 the rig's program table, +0c the loaded Gear effect bundle (its +4:
/// the table of animations 50h..); +10 cursor (<see cref="Cursor"/>); +18 the bundle's sprite bank;</item>
/// <item>+1c s16 motion scale (4096 = 1); +20 slot; +22 / +23 / +34 / +35 / +37 bytes (see the handlers);
/// +2a..+33 queued animation requests (+2b count, +2b+2a slot, +2b+2e animation);</item>
/// <item>+3c track group the waits test; +40 wait counter (01); +42 counter (22); +44/+46 timer and limit (+50 resumes);
/// +48 threshold of the +4c condition (800aeef8); +4c/+50/+54 resume cursors (condition, timer, landing);
/// +58 s16 (800aef68 each frame while nonzero);</item>
/// <item>+70..+74 root angular velocity (s16, 1/8 per update), +76..+7a its acceleration, +7c..+80 root velocity in the
/// Gear's frame, +82..+86 its acceleration; +88..+8c a position goal; +a0 the call return (63).</item>
/// </list>
/// </summary>
public sealed class GearController
{
    public const int RecordSize = 0x110;
    public readonly byte[] Record = new byte[RecordSize];
    /// <summary>+04: the skeleton the programs pose (record 0 is the Gear's root object).</summary>
    public required GearSkeleton Skeleton { get; init; }
    /// <summary>+08 / +0c: program of animation n (below 50h the rig's own, from 50h the loaded bundle's); null = none.</summary>
    public Func<int, byte[]?> Programs = static _ => null;
    /// <summary>The program the cursor runs in, and the cursor (+10) as an offset into it; -1 = no program.</summary>
    public byte[] Program = [];
    public int Cursor = -1;
    /// <summary>+4c, +50, +54: resume cursors (offsets into <see cref="Program"/>); -1 = none.</summary>
    public int ConditionResume = -1, TimerResume = -1, LandingResume = -1;
    /// <summary>+a0: the instruction after the last call (63), resumed by the sub-timeline; -1 = none.</summary>
    public int CallReturn = -1;
    /// <summary>The buffer +a0 points into: the program after a call (63), or a pose's event list after 800ae1bc (11, 18);
    /// null = <see cref="Program"/>. <see cref="TimelineStart"/>: +a4, where a repeating pose event list restarts.</summary>
    public byte[]? TimelineData;
    public int TimelineStart = -1;
    /// <summary>+0c: the loaded Gear effect bundle (04); null = none loaded.</summary>
    public object? Bundle;
    /// <summary>+110: the emitters (+10c of them; a clone shares its source's array); +118: the screen slots (+10e).</summary>
    public GearEmitter[] Emitters = [];
    public GearScreenSlot[] ScreenSlots = [];
    /// <summary>A name for errors (slot or field actor).</summary>
    public string Name = "";
    /// <summary>The animation the program came from (for errors and the host).</summary>
    public int Animation = -1;

    public byte U8(int at) => Record[at];
    public sbyte S8(int at) => (sbyte)Record[at];
    public ushort U16(int at) => XenoBinary.U16(Record, at);
    public short S16(int at) => XenoBinary.S16(Record, at);
    public int S32(int at) => XenoBinary.S32(Record, at);
    public void Set8(int at, int value) => XenoBinary.Set8(Record, at, value);
    public void Set16(int at, int value) => XenoBinary.Set16(Record, at, value);
    public void Set32(int at, int value) => XenoBinary.Set32(Record, at, value);

    public int Slot { get => Record[0x20]; set => Record[0x20] = (byte)value; }
    /// <summary>+1c: the Gear's motion scale (4096 = 1).</summary>
    public int MotionScale { get => S16(0x1c); set => Set16(0x1c, value); }
    /// <summary>+3c: the track group the waits (21) test.</summary>
    public int Group { get => U16(0x3c); set => Set16(0x3c, value); }

    /// <summary>800aa898 (field copy 801e3534): the controller's start state: +3c ffffh, +5c ffh (attached to nothing), +39
    /// 6bh, +2b 0, +98 -1 (no timeline), +58 0, +35/+37/+38 0, +3a -1, the root velocities +70..+8c 0, +8e 1, +36 0, +1e -1
    /// (no ground triangle); no bundle (+0c), cursor (+10) or bank (+18).</summary>
    public void Initialize()
    {
        Set16(0x3c, 0xffff); Set8(0x5c, 0xff); Set8(0x39, 0x6b); Set8(0x2b, 0); Set16(0x98, -1); Set16(0x58, 0);
        Set8(0x35, 0); Set8(0x37, 0); Set8(0x38, 0); Set16(0x3a, -1);
        for (int at = 0x70; at <= 0x8c; at += 2) Set16(at, 0);
        Set16(0x8e, 1); Set8(0x36, 0); Set16(0x1e, -1);
        Bundle = null; Cursor = -1;
    }

    /// <summary>
    /// 800a8d80..800a8db8 / 800a9128..800a9140 (field copy 801e75c4..801e75f4 / 801e7924..801e7948): the rig configuration
    /// record (the model resource's part 3) gives the height +24 (+2), the extents +26 / +28 (+4 / +6), the stance +2a (+a),
    /// the flags +4a (+c), the emitter count +10c (+e) and the screen-slot count +10e (+10); the motion scale +1c is its s16
    /// +8 (the battle's times the arena's s16 +344 &gt;&gt; 12 unless the setup flag 40h, 800a90ec..800a9124).
    /// </summary>
    public void Configure(byte[] config, int arenaScale = 0x1000)
    {
        if (config.Length < 0x12) throw new GearProgramException($"Gear {Name}: the rig configuration record has {config.Length} bytes; 800a8d80 reads up to +11.");
        Set16(0x24, BinaryPrimitives.ReadInt16LittleEndian(config.AsSpan(2)));
        Set16(0x26, BinaryPrimitives.ReadInt16LittleEndian(config.AsSpan(4)));
        Set16(0x28, BinaryPrimitives.ReadInt16LittleEndian(config.AsSpan(6)));
        Set8(0x2a, config[0xa]);
        Set16(0x4a, BinaryPrimitives.ReadInt16LittleEndian(config.AsSpan(0xc)));
        MotionScale = (short)(BinaryPrimitives.ReadInt16LittleEndian(config.AsSpan(8)) * (short)arenaScale >> 12);
        Set8(0x10c, config[0xe]);
        Set8(0x10e, config[0x10]);
        // 800aa6e0: the emitters, each inactive; 800a9154..800a91c8: the screen slots, cleared.
        Emitters = new GearEmitter[config[0xe]];
        for (int i = 0; i < Emitters.Length; i++) Emitters[i] = new GearEmitter();
        ScreenSlots = new GearScreenSlot[config[0x10]];
        for (int i = 0; i < ScreenSlots.Length; i++) ScreenSlots[i] = new GearScreenSlot();
    }

    /// <summary>800aa600: the Gear's height: +24 in its motion scale (+1c) times the root's y scale (record 0 +4e).</summary>
    public int Height() => S16(0x24) * (MotionScale * Skeleton.S16(0, GearSkeleton.Scale + 2) >> 12) >> 12;
    /// <summary>800aa650: the Gear's radius: +26 times root scale x when +4a bit 3, else +28 times root scale z, in its
    /// motion scale (+1c).</summary>
    public int Radius()
    {
        bool wide = (U16(0x4a) & 8) != 0;
        int size = S16(wide ? 0x26 : 0x28), scale = Skeleton.S16(0, GearSkeleton.Scale + (wide ? 0 : 4));
        return size * (MotionScale * scale >> 12) >> 12;
    }
}
