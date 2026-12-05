// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Xeno.Battle;

/// <summary>
/// One sprite task the battle effect VM runs: the retail task record (kernel task objects, 800233a4) kept byte for byte
/// for its scalar fields, so every handler reads and writes the offsets retail does and the sandbox comparison
/// (tests/battlefx retail cases) checks the same bytes. Pointer fields are held as references beside the record:
/// the program bank and cursor (+64), the local-data window (+88), the view frame table (+54), the start header (+58),
/// the cycle callback (+68), the parent (+70) and owner (+74).
/// <list type="bullet">
/// <item>+00/+04/+08 position x/y/z (16.16); +0c/+10/+14 velocity x/y/z; +18 forward speed; +1c gravity;</item>
/// <item>+28..+2a colour bytes; +2b drawing flags; +2c scale (4096 = 1); +30 roll; +32 heading;
/// +34 frame counter (u16);</item>
/// <item>+3c / +40 drawing mode words; +82 speed scale (4096 = 1); +84 ground height; +8c local stack byte;
/// +8e..+9d locals; +9e wait ticks; +a8 VM word (bit 0 travel, 11..16 view-table index, 20..21 view mode,
/// 22..27 draws, 28..29 end state); +ac speed factor ((+ac >> 7) & fff, 100h = 1); +af animation; +b0 default
/// animation.</item>
/// </list>
/// </summary>
/// <summary>The kernel tick a task runs: the battle sprite tick (800bac50, the combatants' sprites), the tick a new task
/// gets (800233a4: 80022df4, which ends the task with its program; drawing type 7 counts it, 80022e8c), or a camera
/// controller's (800bc018).</summary>
public enum BattleEffectTicker : byte { Sprite, EndsWithProgram, CameraController, ModuleDrawing, Orbit }

/// <summary>The model format of a sprite task's drawing object.</summary>
public enum SpriteModelKind : byte { Tmd, FieldModelBlock, FieldModel }

/// <summary>A sprite set record (task +24, 80022224): the picture origin (+4/+6) and the palette place (+8/+0a).</summary>
public sealed class SpriteSetRecord
{
    public (int X, int Y) Origin;
    public (int X, int Y) Clut;
}

public sealed class BattleEffectTask
{
    public BattleEffectTicker Ticker;
    /// <summary>A tick installed in front of the task's own (8001cd6c with the old one kept, 8001cd7c): runs first each
    /// frame (a Gear-timeline effect following its bone, 800afc68).</summary>
    public Action<BattleEffectTask>? Follow;
    public const int RecordSize = 0xb4;
    public readonly byte[] Record;
    public BattleEffectTask() : this(new byte[RecordSize]) { }
    /// <summary>A task over a record another owner keeps (the field entity's drawn object, <c>FieldActor.Model</c>).</summary>
    public BattleEffectTask(byte[] record)
    {
        if (record.Length < RecordSize) throw new ArgumentException($"A sprite task record is {RecordSize:x} bytes; this one has {record.Length:x}.");
        Record = record;
    }
    /// <summary>The bank whose code the cursor points into, and the cursor as a bank offset (+64); -1 = no program.</summary>
    public byte[] Code = [];
    public int Cursor = -1;
    /// <summary>+88: the local-data window (cc), a bank offset.</summary>
    public int Window;
    /// <summary>+58: the header the program started from; +54: its view frame table (bank offsets).</summary>
    public int Header = -1, ViewTable = -1;
    /// <summary>+68: the cycle callback 80/81/82/d4 call (the action playback's, 800bf...); null = none.</summary>
    public Action<BattleEffectTask>? Cycle;
    /// <summary>+70 the spawning task; +74 the task the drawing acts on (its target's sprite: f8 reads that slot's action
    /// result, a4 makes it play a reaction animation); a child inherits it.</summary>
    public BattleEffectTask? Parent, Target;
    /// <summary>The task's place in the kernel's update list (8001cc18 links each new object at the head): a later task has a
    /// larger serial and runs earlier in the frame's pass (8001c964).</summary>
    public long Serial;
    public readonly List<BattleEffectTask> Children = new();
    /// <summary>A name for errors and the host (the combatant slot or the spawn path).</summary>
    public string Name = "";
    /// <summary>Approach callback (fb): the bank offset the task jumps to when it comes within <see cref="CallbackRadius"/>.</summary>
    public int Callback = -1, CallbackRadius;
    public bool Released;
    /// <summary>Kernel task +14 bit 30 (bc a4 / a5): the parent's release of its children (8001ce74) passes this task over.</summary>
    public bool KeepOnRelease;
    /// <summary>Kernel task +14 bit 31: allocated while the action counted its tasks (800591ac); its free counts 80059464 down.</summary>
    public bool Counted;
    /// <summary>The count window (<see cref="BattleEffectVm.OpenTaskCount"/>) the mark belongs to.</summary>
    public int CountWindow;
    /// <summary>A battle module's drawing task (<see cref="BattleEffectTicker.ModuleDrawing"/>): its tick and state.</summary>
    public BattleModuleDrawing? ModuleDrawing;
    /// <summary>+48 / +4c: the task's animation sets; animation n (negative: the alternate set, ~n) -> its bank and header.</summary>
    public Func<int, (byte[] Bank, int Header)>? Animations;
    /// <summary>+48 / +4c as sprite banks (the frames a task draws come from the set its animation started from, +44).</summary>
    public Xeno.Disc.SpriteBank? Primary, Alternate;
    public bool OnAlternate;
    /// <summary>+44: the set attached last (800222bc); null = the primary (a task made before it was tracked).</summary>
    public Xeno.Disc.SpriteBank? Attached;
    /// <summary>+24 when it is another sprite's set record: record fb (800b9814, CopyEnemy) stores the source's +24 pointer in
    /// the actor, which from then on draws the frames and picture origin that record holds (+44 stays its own).</summary>
    public BattleEffectTask? SetRecordOf;
    /// <summary>The frames the task draws: its +24 set record's.</summary>
    public Xeno.Disc.SpriteBank? FrameSet => SetRecordOf is { } shared ? shared.FrameSet : OnAlternate ? Alternate : Primary;
    /// <summary>+60: the bank offset of the frame alias table (be with bit 15), -1 = none.</summary>
    public int AliasTable = -1;
    /// <summary>+20: the task's drawing object (rotation +00..+04, scale +06/+08/+0a, colour +38..+3c, type 15's light angles
    /// +44..+48 and colour +4c..+50), in retail layout.</summary>
    public readonly byte[] Object = new byte[0x54];
    /// <summary>+20 is set: the task has a drawing object (8002435c / 800239a0 and a drawn spawn's 800239f4 / 80023958 give
    /// one; a spawn of drawing mode 0 has none, 80023950).</summary>
    public bool HasObject = true;
    public short ObjectS16(int at) => BinaryPrimitives.ReadInt16LittleEndian(Object.AsSpan(at));
    public void SetObject16(int at, int value) => BinaryPrimitives.WriteInt16LittleEndian(Object.AsSpan(at), unchecked((short)value));
    /// <summary>The drawing object's subgroup table (object +34: eight bytes per subgroup, s8 x / y offsets +0 / +1, s16
    /// rotations x / y / z +2 / +4 / +6), null until the frame build meets a subgroup control (8001dd84: 80031bdc(40h),
    /// cleared by 800234ac); the build writes the offsets (control bit 0x20) and z (bit 0x10: angle &lt;&lt; 4, else 0), cd..cf
    /// the rotations, and 8001e3d8 draws each subgroup through it.</summary>
    public byte[]? SubgroupTable;
    /// <summary>The subgroup table, made (cleared) when the task has none.</summary>
    public byte[] MakeSubgroupTable() => SubgroupTable ??= new byte[64];
    /// <summary>f3: the TMD the drawing object draws (object +34 = its first object, packets +2c..+30 built from it), as
    /// the bank and offset of the TMD; null = none.</summary>
    public byte[]? Model;
    /// <summary>The drawing routine a sub-opcode installed in the kernel task (+1c; sub 2c: 80025a88), 0 = the type's.</summary>
    public uint DrawRoutine;
    public int ModelAt = -1;
    /// <summary>The colours of the TMD model's two packet buffers (object +2c / +30; <see cref="BattleModelPackets"/>), null
    /// while a buffer holds what 800b1720 built at f3; <see cref="PacketLightsUnknown"/>: a type-7 draw without +40 bit 1
    /// lit the buffer with light registers left by other drawing.</summary>
    public readonly byte[]?[] PacketColours = new byte[]?[2];
    public readonly bool[] PacketLightsUnknown = new bool[2];
    /// <summary>What <see cref="Model"/> holds at <see cref="ModelAt"/>: a TMD (f3, the battle's 800c1a84), one sprite-model
    /// block (f5, prepared by 8002c59c) or a field model whose first block header object +34 names (f6, 8002c3e8, the
    /// model starting 10h before).</summary>
    public SpriteModelKind ModelKind;
    /// <summary>+7c: the travel record a sprite made outside a battle carries (8002435c sets +a8 bit 0 and clears its +18 when
    /// 800591ad is clear; in a battle it clears the bit and the record's +8 / +0c). Kernel handlers read it while the bit is
    /// set: +00 the vertical speed a1 takes, +04 the gravity a3 takes (each when non-zero), +0c the word c6 / c9 write
    /// (the field's sprite setup reads 0xff there after the first tick, 80076f88), +14 the field actor (80076f6c), +18.
    /// Null = none.</summary>
    public byte[]? Travel;
    /// <summary>+24: the set record the task draws through (80023a48 hands a child its parent's, or the record its caller
    /// names: the ability record 8005a474 of a cast, a Gear bundle's); its picture origin +4/+6 and CLUT +8/+0a.</summary>
    public SpriteSetRecord SetRecord = new();
    /// <summary>The set record in effect: a CopyEnemy actor's is its source's (<see cref="SetRecordOf"/>).</summary>
    public SpriteSetRecord Place => SetRecordOf is { } shared ? shared.Place : SetRecord;
    /// <summary>+24 +4 / +6: the picture origin of the sprite's set record (8002435c from its creation arguments).</summary>
    public (int X, int Y) SetOrigin { get => Place.Origin; set { if (SetRecordOf != null) throw new BattleEffectException($"Sprite task {Name} writes the picture origin of a set record it shares (+24 of {SetRecordOf.Name})."); SetRecord.Origin = value; } }
    /// <summary>The drawing object's built parts (+30, <see cref="Xeno.Disc.SpriteBank.PartSize"/> bytes each, written by the
    /// frame build 8001dae8; +40 bits 2..7 count them).</summary>
    public readonly byte[] Parts = new byte[64 * Xeno.Disc.SpriteBank.PartSize];
    /// <summary>The order the task joined the frame build list (8001d2b0 with +40 bit 17 clear).</summary>
    public long BuildOrder;
    /// <summary>A frame build has written <see cref="Parts"/> (the buffer holds no retail parts before).</summary>
    public bool PartsBuilt;
    /// <summary>The native part-cache rebuilds completed for this object (8001dae8).</summary>
    public long PartsRevision;
    /// <summary>+40 bits 2..7: the parts the last build made.</summary>
    public int PartCount => (int)((U32(0x40) >> 2) & 0x3f);
    public const int TravelSize = 0x20;
    public int TravelS32(int at) => XenoBinary.S32(TravelRecord, at);
    public ushort TravelU16(int at) => XenoBinary.U16(TravelRecord, at);
    public void SetTravel16(int at, int value) => XenoBinary.Set16(TravelRecord, at, value);
    public void SetTravel32(int at, int value) => XenoBinary.Set32(TravelRecord, at, value);
    private byte[] TravelRecord => Travel ?? throw new BattleEffectException($"Sprite task {Name}: +a8 bit 0 is set and a handler reads the travel record (+7c), which the task does not have.");
    public bool Travelling => (VmWord & 1) != 0;
    /// <summary>Travel record +0c: the signal c6 / c9 write (the field's fe c1 reads it for a party actor's sprite and clears
    /// it unless it is 1, 80088578..800885bc).</summary>
    public int Signal { get => TravelU16(0xc); set => SetTravel16(0xc, value); }
    /// <summary>Travel record +18: the page table 8002303c(task, count, 0) allocates (count entries of x, y; entry 0 the set
    /// record's picture origin +24 +4 / +6, the field's fe a6 / fe a7 write the rest). A sprite piece's page bits (format
    /// bits 1..3) choose its entry (8001d8b8). These are entries 1 and up; null = no table (8002435c clears +18).</summary>
    public (int X, int Y)[]? Pages;

    /// <summary>+50: the task's sound set (the drawing bundle's seds/wds), null = none (sounds of the set are skipped).</summary>
    public object? SoundSet;

    public byte U8(int at) => Record[at];
    public sbyte S8(int at) => (sbyte)Record[at];
    public ushort U16(int at) => XenoBinary.U16(Record, at);
    public short S16(int at) => XenoBinary.S16(Record, at);
    public uint U32(int at) => XenoBinary.U32(Record, at);
    public int S32(int at) => XenoBinary.S32(Record, at);
    public void Set8(int at, int value) => XenoBinary.Set8(Record, at, value);
    public void Set16(int at, int value) => XenoBinary.Set16(Record, at, value);
    public void Set32(int at, int value) => XenoBinary.Set32(Record, at, value);
    public void Set32(int at, uint value) => XenoBinary.Set32(Record, at, value);

    /// <summary>The combatant slot of a battle sprite: +a8 bits 30..31 and +ac bits 0..1 (high), as 800c1924 reads them.</summary>
    public int Slot { get => (int)(VmWord >> 30) | (int)(SpeedWord & 3) << 2; set { VmWord = (VmWord & 0x3fffffffu) | (uint)(value & 3) << 30; SpeedWord = (SpeedWord & ~3u) | (uint)(value >> 2) & 3; } }
    public int Wait { get => S16(0x9e); set => Set16(0x9e, value); }
    public int Frame { get => U16(0x34); set => Set16(0x34, value); }
    public uint VmWord { get => U32(0xa8); set => Set32(0xa8, value); }
    public uint SpeedWord { get => U32(0xac); set => Set32(0xac, value); }
    /// <summary>(+ac >> 7) & fff: the task's time factor, 100h = normal speed.</summary>
    public int TimeFactor => (int)((SpeedWord >> 7) & 0xfff);
    public int LocalStack { get => S8(0x8c); set => Set8(0x8c, value); }
    public int Animation { get => S8(0xaf); set => Set8(0xaf, value); }

    /// <summary>80023804, a new task record: drawing code +2b = 2dh (a textured sprite with raw texture), drawing words
    /// cleared, time factor 100h (+ac), local stack byte 10h; the rest is zero.</summary>
    public void Initialize()
    {
        Set8(0x2b, 0x2d); SpeedWord = 0x100u << 7; LocalStack = 0x10;
    }
}
