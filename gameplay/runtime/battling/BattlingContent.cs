// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;

namespace Xeno.Battling;

/// <summary>A point on a Gear's skeleton as the point reader 80073b7c takes it: a bone of the node array and a
/// vertex word. Vertex 0, or a bone without a model, is the bone origin; any other vertex is the 1-based vertex of
/// the bone's model block, whose s16 coordinates the installer resolved into Offset.</summary>
public struct BattlingJoint
{
    public byte Bone;
    public short Vertex;
    public short X, Y, Z;
}

public enum BattlingEventKind : byte { Hit=0, Sounds=1, Effect=2, Snap=3, HidePart=4, ShowPart=5 }

/// <summary>One animation event record (record byte 0 dispatched through 8006fc18): hit/shot {0, kind, boneA,
/// boneB, vA, vB}, sounds {1, -, s1, s2}, effect {2, effect, boneA, boneB, vA, vB}, snap {3}, hide {4, bone}, show
/// {5, bone}.</summary>
public sealed class BattlingEventRecord
{
    public BattlingEventKind Kind;
    /// <summary>Hit kind (record byte 1), effect number, or the part's bone.</summary>
    public byte Value;
    public BattlingJoint A, B;
    public byte FirstSound, SecondSound;
}

public readonly record struct BattlingEventEntry(byte First, byte Last, BattlingEventRecord Record);

/// <summary>One of the 48 animation slots of a Gear: the motion it plays, the slot word (low byte blend frames
/// 80074cbc, high byte rate 80074d04) and its event list (null: the list offset is 0).</summary>
public sealed class BattlingAnimationSlot
{
    public int Motion;
    public byte BlendFrames, Rate;
    public BattlingEventEntry[] Events=[];
}

/// <summary>A distinct motion as the installer expands it: for every frame counter value c = 1..Frames the six
/// channel words (rotation x, y, z, translation x, y, z) of every bone that the motion stepper 8008b730 targets
/// once its counter is c.</summary>
public sealed class BattlingMotionClip
{
    public int Frames;
    public short[] Values=[];
}

/// <summary>Everything the simulation reads of one Gear: its rule data, skeleton, motions, animation slots, events
/// and the parameter block header (Gear file word +0x10).</summary>
public sealed class BattlingGearData
{
    public const int Slots=48, Channels=6;
    public int Id;
    public string Name="";
    public BattlingGearRules Rules=null!;
    public BattlingBone[] Rest=[];
    /// <summary>Whether the bone's node is a model node (type 1): its model block is not -1.</summary>
    public bool[] Modelled=[];
    public readonly BattlingAnimationSlot[] Animations=new BattlingAnimationSlot[Slots];
    public BattlingMotionClip[] Motions=[];
    /// <summary>Parameter block +0/+8 bottom joint, +1/+4 and +2/+6 top joints (8007920c).</summary>
    public BattlingJoint Bottom, TopA, TopB;
    /// <summary>+0x13 hurt radius (80075cb0).</summary>
    public byte HurtRadius;
    /// <summary>+0xc animation speed, +0xf move speed, +0x20 model scale (80078f48).</summary>
    public short AnimationSpeed, MoveSpeed, ModelScale;
    /// <summary>The hidden-part list (+0x30, count +0xe) and, for Gear 13, bone 13 (80074a78).</summary>
    public byte[] HiddenParts=[];
    /// <summary>+0x10..+0x12: the hit-flash colour (fighter +0x15d4).</summary>
    public byte[] FlashColour=[];
    /// <summary>Rule record bytes +6..+9 (all 0x80): the computer opponent's per-Gear parameters.</summary>
    public byte[] ComputerParameters=[];
    /// <summary>The parameter block's header words the victory text and the result table read: +0x24 the camera's angle, +0x26
    /// its lift, +0x28 the reference's lift, +0x2a the camera's distance (8007a768), +0x2c the victory animation's loop (8007a884).</summary>
    public short VictoryAngle, VictoryCameraLift, VictoryReferenceLift, VictoryDistance, VictoryLoop;
    /// <summary>The result table's words (800725b0): +0x14 the model's tilt, +0x16 its spin a frame, +0x18 / +0x1a its
    /// height and depth before the screen, +0x1c its scale, +0x1e its first turn.</summary>
    public short ResultTilt, ResultSpin, ResultY, ResultZ, ResultScale, ResultTurn;
}

public readonly record struct BattlingAnimationType(byte Type, sbyte Next);

/// <summary>Projectile type record of table 800910f4.</summary>
public readonly record struct BattlingProjectileType(short Homing, byte Behaviour, byte Life, byte Speed, byte Mode, byte SpawnEffect);

/// <summary>Everything the simulation reads of the Battling program (kernel module 4) and its data files, decoded from
/// the disc copy (<see cref="BattlingProgram"/>). Godot-free.</summary>
public sealed class BattlingContent
{
    public readonly BattlingArctangent Arctangent;
    public readonly BattlingFighterTables Tables;
    public readonly BattlingAnimationType[] AnimationTypes;
    public readonly BattlingProjectileType[] ProjectileTypes;
    public readonly BattlingGearData[] Gears;
    /// <summary>Program table 800925a4: the computer opponent's command sequences.</summary>
    public readonly byte[] ComputerSequences;

    public BattlingContent(BattlingProgram program)
    {
        Arctangent=BattlingArctangent.FromExecutable(program.Executable);
        var (x,y)=program.PadAxes();
        Tables=new(Arctangent,x,y,program.ComboTree()) { Rebalanced=program.Rebalanced };
        ComputerSequences=program.ComputerSequences();
        AnimationTypes=program.AnimationTypes();
        ProjectileTypes=program.ProjectileTypes();
        var rules=program.RuleRecords(); var names=program.GearNames(); var classes=program.ClassBits(); var extra=program.ExtraHiddenPart();
        Gears=new BattlingGearData[BattlingProgram.GearCount];
        for (int gear=0;gear<Gears.Length;gear++)
        {
            Gears[gear]=Gear(new BattlingGearFile(gear,program.GearFile(gear)),rules.AsSpan(gear*BattlingProgram.RuleRecordSize,BattlingProgram.RuleRecordSize),names[gear],classes[gear],extra);
            foreach (var combo in Gears[gear].Rules.Combos)
                if (combo.Attack!=0 && 0x12+combo.Attack>=AnimationTypes.Length) throw new System.IO.InvalidDataException($"Battling Gear {gear}: a combo animation has no type.");
        }
    }

    /// <summary>
    /// One Gear as the setup 80084c88 and the round reset read it. Rule record (80092874 + Gear * 0x20): s16 +0 the
    /// power percentage (80077c74), +6..+9 the computer opponent's bytes (fighter +0x15fc), +9 + state the damage of
    /// the move entering combo state 0..14 (80077c40), +0x18 the ether shot power. Parameter block (fighter +0x8fc):
    /// +0 bottom joint bone with its vertex at +8 (80079434), +1 / +2 the top joint bones with vertices +4 / +6
    /// (80079230..800792b8), +3 body radius (80078a64), +0xc animation speed (80079080), +0xe the hidden-part count
    /// and u32 +0x30 its list (80084e00, 80074a18), +0xf move speed (80079074), +0x10..+0x12 the hit-flash colour
    /// (80084e1c), +0x13 hurt radius (80075cb0), +0x20 root scale (80078f48).
    /// </summary>
    static BattlingGearData Gear(BattlingGearFile file, System.ReadOnlySpan<byte> record, string name, byte classBits, (int Gear, int Bone) extra)
    {
        int gearId=file.Gear;
        byte[] block=file.ParameterBlock.ToArray();
        if (block.Length<BattlingGearFile.ParameterHeader+2*BattlingGearFile.Slots) throw new System.IO.InvalidDataException($"Battling Gear {gearId}: truncated parameter block.");
        var data=new BattlingGearData { Id=gearId,Name=name };
        var rules=new BattlingGearRules { Id=(byte)gearId,ClassBits=classBits,PowerPercent=System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(record),ShotPower=record[0x18],BodyRadius=block[3] };
        rules.Hp=System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(record[2..]);
        rules.BoostHeat=record[0x1b]; rules.RampRise=record[0x1c]; rules.RampFall=record[0x1d]; rules.ShotHeatEighths=record[0x1e]; rules.KnockDownLoad=record[0x1f];
        data.ComputerParameters=record.Slice(6,4).ToArray();
        for (int weight=0;weight<3;weight++) rules.ComputerWeights[weight]=record[6+weight];
        for (int state=0;state<BattlingGearRules.ComboStates;state++) rules.MoveDamage[state]=record[9+state];
        for (int state=0;state<BattlingGearRules.ComboStates;state++)
        {
            var combo=file.Combo(state);
            if (combo[0]>14) throw new System.IO.InvalidDataException($"Battling Gear {gearId}: a combo names an unknown attack.");
            rules.Combos[state]=new BattlingComboEntry { Attack=combo[0],Lunge=combo[1],Trail=combo[2],Class=combo[3] };
        }
        data.Rules=rules;
        data.Rest=file.Bones; data.Modelled=new bool[file.Bones.Length];
        for (int bone=0;bone<data.Rest.Length;bone++) data.Modelled[bone]=file.BoneModels[bone]>=0;
        short S16(int at)=>System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(block.AsSpan(at));
        data.Bottom=file.Joint(block[0],S16(8)); data.TopA=file.Joint(block[1],S16(4)); data.TopB=file.Joint(block[2],S16(6));
        data.HurtRadius=block[0x13];
        data.ResultTilt=S16(0x14); data.ResultSpin=S16(0x16); data.ResultY=S16(0x18); data.ResultZ=S16(0x1a); data.ResultScale=S16(0x1c); data.ResultTurn=S16(0x1e);
        data.VictoryAngle=S16(0x24); data.VictoryCameraLift=S16(0x26); data.VictoryReferenceLift=S16(0x28); data.VictoryDistance=S16(0x2a); data.VictoryLoop=S16(0x2c);
        data.AnimationSpeed=S16(0xc); data.MoveSpeed=block[0xf]; data.ModelScale=S16(0x20);
        if (data.ModelScale<=0) throw new System.IO.InvalidDataException($"Battling Gear {gearId}: invalid model scale.");
        int hiddenCount=block[0xe], hiddenAt=(int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(0x30));
        if (hiddenCount!=0 && (hiddenAt<BattlingGearFile.ParameterHeader || hiddenAt+hiddenCount>block.Length)) throw new System.IO.InvalidDataException($"Battling Gear {gearId}: the hidden-part list lies outside the parameter block.");
        var hidden=new List<byte>(hiddenCount==0?System.ReadOnlySpan<byte>.Empty.ToArray():block.AsSpan(hiddenAt,hiddenCount).ToArray());
        // 80074a78: the program's own Gear compare adds one more part (read from its instructions).
        if (gearId==extra.Gear) hidden.Add((byte)extra.Bone);
        data.HiddenParts=hidden.ToArray();
        foreach (byte part in data.HiddenParts) if (part>=data.Rest.Length) throw new System.IO.InvalidDataException($"Battling Gear {gearId}: a hidden part names a missing bone.");
        data.FlashColour=block.AsSpan(0x10,3).ToArray();
        // Distinct motions in slot order; a slot repeating an earlier offset shares its motion.
        var motions=new List<BattlingMotionClip>(); var byOffset=new Dictionary<int,int>();
        for (int slot=0;slot<BattlingGearData.Slots;slot++)
        {
            int offset=file.MotionOffset(slot);
            if (!byOffset.TryGetValue(offset,out int motion)) { motion=motions.Count; byOffset.Add(offset,motion); motions.Add(file.Motion(offset)); }
            ushort word=file.SlotWord(slot);
            data.Animations[slot]=new BattlingAnimationSlot { Motion=motion,BlendFrames=(byte)word,Rate=(byte)(word>>8),Events=file.Events(slot) };
        }
        data.Motions=motions.ToArray();
        return data;
    }
}
