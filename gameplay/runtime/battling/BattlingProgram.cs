// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Xeno.Disc;

namespace Xeno.Battling;

/// <summary>One record of the arena colour table 8009178c (17 bytes, read every frame by 80082a70): bytes 0..2 the
/// sky quads' top vertex colour (80082b20..80082b78), 8..10 their bottom colour, the clear colour of both draw
/// environments and the GTE far colour (80082b80..80082be8, 8004a10c), 12..14 the kernel colour word 80059598
/// (8002c6e0 at 80082afc) that the terrain renderer gives every triangle (0x80 leaves a texel unscaled).</summary>
public readonly record struct BattlingArenaColours(byte TopRed, byte TopGreen, byte TopBlue, byte BottomRed, byte BottomGreen, byte BottomBlue, byte TerrainRed, byte TerrainGreen, byte TerrainBlue);

/// <summary>One glyph of the HUD font table 80091230 (TIM 14): u, v, width, height.</summary>
public readonly record struct BattlingGlyph(byte U, byte V, byte Width, byte Height);

/// <summary>
/// The Battling program, kernel module 4, read from the disc as the kernel loads it: 80019a2c reads the module's file
/// id from the kernel table 8004eaa0 (one word a module) under directory selection 80028470(0, 1), which 800289d0
/// resolves to file dirs[1] + id - 2; the file is LZ-packed and runs at 8006faf0 (entry 80088e90). Its data lives
/// under two further selections: dirs[0x30] (rule records id 3, terrain id 4, common textures id 5, portraits id 6)
/// and dirs[0x31] (Gear g is id g + 2). Every table here is read from the program image or the boot executable at the
/// address the program reads it from.
/// </summary>
public sealed class BattlingProgram
{
    public const uint Base=0x8006faf0, Entry=0x80088e90, ModuleTable=0x8004eaa0;
    public const int Module=4, ModuleDirectory=1, DataDirectory=0x30, GearDirectory=0x31;
    public const int RulesFile=3, TerrainFile=4, TexturesFile=5, PortraitsFile=6, GearCount=49, RuleRecordSize=0x20;
    /// <summary>The first instruction of the entry (addiu $sp, $sp, -0x40), the image guard.</summary>
    const uint EntryWord=0x27bdffc0;

    public readonly XenoDisc Disc;
    /// <summary>The unpacked program image, loaded at <see cref="Base"/>.</summary>
    public readonly byte[] Image;
    /// <summary>The boot executable (PS-X EXE: load address at +24, image from +2048).</summary>
    public readonly byte[] Executable;
    readonly bool _japanese;
    readonly int _dataDelta;

    /// <summary>The Perfect Works Build rebalance of the fight rules (its option builds; the bug-fix build keeps retail):
    /// per-Gear HP, ramps, speed factor, boost and shot heat and knock-down load from rule record bytes +0, +2 and
    /// +1bh..+1fh, and the rewritten heat, stagger, hit, reaction, menu and opponent routines. Identified by the SHA-256
    /// of every rewritten word (<see cref="RebalancedRanges"/>); any other words there refuse the program. The Japanese
    /// program is retail.</summary>
    public readonly bool Rebalanced;
    static readonly uint[] RebalancedRanges=
    [
        0x80071194, 0x800711ac, 0x800711bc, 0x800711c0, 0x800711d0, 0x800711d4, 0x800711e4, 0x800711e8, 0x800711f8, 0x800711fc, 0x8007120c, 0x80071210, 0x80073e78, 0x80073e88, 0x8007432c, 0x80074334,
        0x80074350, 0x80074358, 0x80075be0, 0x80075be4, 0x80075cd4, 0x80075cd8, 0x80075cf4, 0x80075cf8, 0x80075d40, 0x80075d4c, 0x80075d5c, 0x80075dcc, 0x80075df0, 0x80075e40, 0x80075eac, 0x80075ecc,
        0x8007615c, 0x8007629c, 0x80076390, 0x80076438, 0x80076564, 0x80076568, 0x800765b8, 0x800765d8, 0x8007685c, 0x8007686c, 0x80076a14, 0x80076a18, 0x80076a38, 0x80076a3c, 0x80076a5c, 0x80076a60,
        0x80076a80, 0x80076a9c, 0x80076ab0, 0x80076ac4, 0x80076ae0, 0x80076ae4, 0x8007706c, 0x80077164, 0x80077174, 0x800771dc, 0x80077650, 0x80077654, 0x80077918, 0x800779fc, 0x80077af4, 0x80077afc,
        0x80077b1c, 0x80077b24, 0x80077b6c, 0x80077b70, 0x80077c44, 0x80077c88, 0x80078004, 0x80078008, 0x80078098, 0x8007809c, 0x80078f4c, 0x80078fcc, 0x80079004, 0x80079008, 0x8007a0e8, 0x8007a0f8,
        0x8007b10c, 0x8007b118, 0x80080358, 0x8008035c, 0x800804d0, 0x800804d4, 0x80080a04, 0x80080a54, 0x8008ef84, 0x8008ef88, 0x8008f02c, 0x8008f03c, 0x8008f070, 0x8008f074, 0x8008f570, 0x8008f574,
        0x8008f590, 0x8008f594, 0x8008f980, 0x8008f990, 0x8008fc64, 0x8008fc6c, 0x8008fca0, 0x8008fcb0, 0x8008fefc, 0x8008ff00, 0x8008ffa0, 0x8008ffa4, 0x8009008c, 0x80090090, 0x800900ac, 0x800900b0,
        0x800900cc, 0x800900d0, 0x800906ac, 0x800906b0, 0x800906fc, 0x80090700, 0x8009081c, 0x80090820, 0x80090a60, 0x80090a64, 0x80090af8, 0x80090afc, 0x80090c18, 0x80090c1c, 0x80090d1c, 0x80090d28,
        0x80090df0, 0x80090df8
    ];
    const string RetailRulesHash="2655bfbbc18bcdfd1693b045cfbfafbccb834cb7bae10aeea5ec5e416d3a98dc", RebalancedRulesHash="534d8c90030bbec7b7caa74ee86ff717ebf6eb4c2c3ffe2aea99082c5c230906";

    public BattlingProgram(XenoDisc disc)
    {
        Disc=disc??throw new ArgumentNullException(nameof(disc));
        Executable=disc.Executable();
        if (Executable.Length<2048+28) throw new InvalidDataException("The boot executable has no header.");
        _japanese=XenoExecutable.IsJapanese(Executable);
        _dataDelta=_japanese ? -0x54 : 0;
        int id=(int)ExecutableWord(ModuleTable+Module*4);
        Image=XenoDisc.Unpack(KernelFile(ModuleDirectory,id));
        if (!_japanese && (Entry-Base+4>Image.Length || Word(Entry)!=EntryWord)) throw new InvalidDataException("This disc does not hold the expected Battling program (kernel module 4).");
        if (_japanese) return;
        var words=new System.Collections.Generic.List<byte>();
        for (int range=0;range<RebalancedRanges.Length;range+=2) words.AddRange(Image.AsSpan((int)(RebalancedRanges[range]-Base),(int)(RebalancedRanges[range+1]-RebalancedRanges[range])).ToArray());
        string hash=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(words.ToArray()));
        Rebalanced=hash switch
        {
            RetailRulesHash=>false,
            RebalancedRulesHash=>true,
            _=>throw new InvalidDataException("The Battling program holds a rewrite of its fight rules that Xeno does not port."),
        };
    }

    /// <summary>800289d0 under the selection 80028470(directory, n): file id N is file dirs[directory] + N - 2.</summary>
    public byte[] KernelFile(int directory, int id)
    {
        if (id<1) throw new InvalidDataException($"Kernel file id {id} under directory {directory:#x} is not a file id.");
        if ((uint)directory>=(uint)Disc.Directories.Count || Disc.Directories[directory]<0) throw new InvalidDataException($"The disc has no directory {directory:#x}.");
        return Disc.DirectoryFile(directory,id-2);
    }

    /// <summary>A file of the data selection dirs[0x30], unpacked (8008550c, 800854e8, 80085560); the portrait file is
    /// read as stored (8007efb4).</summary>
    public byte[] DataFile(int id)=>id==PortraitsFile?KernelFile(DataDirectory,id):XenoDisc.Unpack(KernelFile(DataDirectory,id));

    /// <summary>The program start's file list 800917c0 (80029afc, read as stored): file 2 is the program's sound set, which
    /// 80085448 registers (80038428) from [800917cc]; file 1 (its music, [800917c4]) starts only when the word 800917f0 is
    /// set, and this build leaves it 0.</summary>
    public byte[] SoundSet()
    {
        var seds=KernelFile(DataDirectory,2);
        if (seds.Length<0x18 || !seds.AsSpan(0,4).SequenceEqual("seds"u8)) throw new InvalidDataException("The Battling sound set (data file 2) is not a seds.");
        return seds;
    }

    /// <summary>The Gear file 8008509c loads for a Gear id: id Gear + 2 under dirs[0x31], unpacked.</summary>
    public byte[] GearFile(int gear)
    {
        if ((uint)gear>=GearCount) throw new ArgumentOutOfRangeException(nameof(gear),gear,"The Battling program knows Gears 0..48.");
        return XenoDisc.Unpack(KernelFile(GearDirectory,gear+2));
    }

    /// <summary>The sectors 8008509c's asynchronous read of a Gear's file takes (its stored size in 0x800-byte sectors).</summary>
    public int GearFileSectors(int gear)=>(KernelFile(GearDirectory,gear+2).Length+0x7ff)/0x800;

    int At(uint address, int size)
    {
        long offset=(long)address-Base + (address >= 0x80091000u ? _dataDelta : 0);
        if (offset<0 || offset+size>Image.Length) throw new InvalidDataException($"Address {address:x8} lies outside the Battling program.");
        return (int)offset;
    }

    public ReadOnlySpan<byte> Bytes(uint address, int count)=>Image.AsSpan(At(address,count),count);
    public uint Word(uint address)=>BinaryPrimitives.ReadUInt32LittleEndian(Bytes(address,4));
    public short Half(uint address)=>BinaryPrimitives.ReadInt16LittleEndian(Bytes(address,2));

    public ReadOnlySpan<byte> ExecutableBytes(uint address, int count)
    {
        int offset=XenoExecutable.FileOffset(Executable, address);
        if (offset<2048 || offset+count>Executable.Length) throw new InvalidDataException($"Address {address:x8} lies outside the boot executable.");
        return Executable.AsSpan(offset,count);
    }
    public uint ExecutableWord(uint address)=>BinaryPrimitives.ReadUInt32LittleEndian(ExecutableBytes(address,4));

    /// <summary>The 16-bit immediate of `ori register, $zero, imm` at address.</summary>
    ushort Immediate(uint address, int register)
    {
        uint word=Word(address);
        if (word>>16!=(0x3400u|(uint)register)) throw new InvalidDataException($"Unexpected Battling instruction {word:x8} at {address:x8}.");
        return (ushort)word;
    }

    // ---- program tables ------------------------------------------------------------------------------------------

    /// <summary>Combo tree 80091178 (80077a38..80077a70): the next combo state after attack A at state * 2 and after
    /// attack B at state * 2 + 1.</summary>
    public byte[] ComboTree()=>Bytes(0x80091178,BattlingFighterTables.ComboTreeEntries).ToArray();

    /// <summary>800925a4: three command bytes per move 0..13 the computer opponent queues for a combo (8008ffec).</summary>
    public byte[] ComputerSequences()=>Bytes(0x800925a4,42).ToArray();

    /// <summary>Animation ids 0..0x11 are fixed states and 0x12 + n plays attack n = 1..14 (80077bf4).</summary>
    public const int AnimationTypeCount=0x12+15;

    /// <summary>80091130: {u8 type, s8 next animation (-1 none)} per animation id (80074c18; type 80074d8c/80074e28,
    /// next 80074eb8).</summary>
    public BattlingAnimationType[] AnimationTypes()
    {
        var bytes=Bytes(0x80091130,AnimationTypeCount*2); var types=new BattlingAnimationType[AnimationTypeCount];
        for (int index=0;index<types.Length;index++)
        {
            byte type=bytes[index*2]; sbyte next=(sbyte)bytes[index*2+1];
            if (type>3 || next<-1 || next>=AnimationTypeCount) throw new InvalidDataException($"Battling animation type {index} is invalid.");
            types[index]=new(type,next);
        }
        return types;
    }

    public const int ProjectileTypeCount=7;

    /// <summary>800910f4, eight bytes a type (spawn 800734dc): u16 homing weight (80073564), u8 behaviour (80073588),
    /// life (8007357c), speed (80073570), mode (80073594), spawn effect (800735a4).</summary>
    public BattlingProjectileType[] ProjectileTypes()
    {
        var types=new BattlingProjectileType[ProjectileTypeCount];
        for (int index=0;index<types.Length;index++)
        {
            var record=Bytes(0x800910f4+(uint)index*8,8); ushort homing=BinaryPrimitives.ReadUInt16LittleEndian(record);
            if (homing>0x1000) throw new InvalidDataException($"Battling projectile type {index} is invalid.");
            types[index]=new((short)homing,record[2],record[3],record[4],record[5],record[6]);
        }
        return types;
    }

    /// <summary>
    /// Fighter +0x90a per Gear id, as the setup 80084c88 derives it: 80084d50 clears the byte, then a Gear id - 3 below
    /// 0x28 (80084d5c, 80084d60) dispatches through the jump table 800701c0; each case ORs its bits into the byte with
    /// `ori $v0, $v0, imm` (and may fall into the next case) until it reaches the common exit, the default target of
    /// 80084d64. The cases are walked here instruction by instruction.
    /// </summary>
    public byte[] ClassBits()
    {
        uint subtract=Word(0x80084d5c), bound=Word(0x80084d60), branch=Word(0x80084d64), table=Word(0x80084d70), load=Word(0x80084d78);
        if (subtract!=0x2484fffd || bound>>16!=0x2c82 || branch>>16!=0x1040 || table!=0x3c018007 || load>>16!=0x8c22) throw new InvalidDataException("Unexpected Battling Gear class switch.");
        int first=3, cases=(ushort)bound; uint exit=0x80084d64+4+(uint)((short)branch<<2);
        uint jumps=0x80070000+(uint)(short)load;
        var bits=new byte[GearCount];
        for (int gear=first;gear<Math.Min(GearCount,first+cases);gear++)
        {
            uint pc=Word(jumps+(uint)(gear-first)*4); int value=0, steps=0;
            while (pc!=exit)
            {
                if (++steps>64) throw new InvalidDataException($"The Battling class case of Gear {gear} does not reach its exit.");
                uint word=Word(pc), next=pc+4;
                if (word>>26==2) { uint target=(pc&0xf0000000)|(word&0x3ffffff)<<2; value|=Ori(Word(pc+4)); next=target; }
                else value|=Ori(word);
                pc=next;
            }
            bits[gear]=(byte)value;
        }
        return bits;
        // `ori $v0, $v0, imm` ORs a class bit into the loaded byte; any other instruction leaves the value.
        static int Ori(uint word)=>word>>16==0x3442?(int)(word&0xffff):0;
    }

    /// <summary>Table 80091964, twelve bytes per Gear (bound 0x31 at 8007ef34): {u32 id, model name, display name}.
    /// The display name is the one the selection list and versus banner draw (80072a74).</summary>
    public string[] GearNames()
    {
        var names=new string[GearCount];
        for (int gear=0;gear<GearCount;gear++)
        {
            uint record=0x80091964+(uint)gear*12;
            if (Word(record)!=gear) throw new InvalidDataException("The Battling Gear table is out of order.");
            uint pointer=Word(record+8); int start=At(pointer,1), end=start;
            while (end<Image.Length && Image[end]!=0) end++;
            if (end==start || end==Image.Length) throw new InvalidDataException($"Battling Gear {gear} has no name.");
            for (int at=start;at<end;at++) if (Image[at] is <32 or >=127) throw new InvalidDataException($"Battling Gear {gear} has an invalid name.");
            names[gear]=System.Text.Encoding.ASCII.GetString(Image,start,end-start);
        }
        return names;
    }

    /// <summary>Kernel 80035884 / 800358a0: the analog axis byte for a d-pad nibble (held word >> 12), tables
    /// 8005020c and 8005021c of the boot executable.</summary>
    public (byte[] X, byte[] Y) PadAxes()
    {
        byte[] x=ExecutableBytes(0x8005020c,BattlingFighterTables.DigitalEntries).ToArray(), y=ExecutableBytes(0x8005021c,BattlingFighterTables.DigitalEntries).ToArray();
        if (x[0]!=0x80 || y[0]!=0x80) throw new InvalidDataException("Unexpected pad axis tables.");
        return (x,y);
    }

    public const int ArenaColourCount=3, ArenaColourSize=17;

    /// <summary>The arena colour records of 8009178c, indexed by byte 800928b4 times 17 (80082a98..80082aa8).</summary>
    public BattlingArenaColours[] ArenaColours()
    {
        uint table=0x8009178c;
        if (Word(0x80082a98)!=0x00031100 || Word(0x80082a9c)!=0x00431021 || Word(0x80082aa0)!=(0x3c030000|(table+0x8000)>>16) || Word(0x80082aa4)!=(0x24630000|(table&0xffff))) throw new InvalidDataException("Unexpected Battling arena colour lookup.");
        var records=new BattlingArenaColours[ArenaColourCount];
        for (int index=0;index<records.Length;index++)
        {
            var r=Bytes(table+(uint)(index*ArenaColourSize),ArenaColourSize);
            records[index]=new(r[0],r[1],r[2],r[8],r[9],r[10],r[12],r[13],r[14]);
        }
        return records;
    }

    /// <summary>The arena colour index a field bout leaves in 800928b4. Program start clears it (80085664); rule 0
    /// (80085708, its delay slot 8008570c loading $s0) compares the opponent Gear 8009279c with the immediate of
    /// 80085760 and stores $s0 when they are equal (80085764..80085770). Other rules leave 0.</summary>
    public (int Rule, int Gear, int Index) ArenaColourByOpponent()
    {
        if (Word(0x80085708)!=0x10800007 || Word(0x80085764)>>16!=0x1462 || Word(0x80085770)!=0xa03028b4) throw new InvalidDataException("Unexpected Battling arena colour selection.");
        int index=Immediate(0x8008570c,16), gear=Immediate(0x80085760,2);
        if (index>=ArenaColourCount || gear>=GearCount) throw new InvalidDataException("The Battling arena colour selection names a missing record.");
        return (0,gear,index);
    }

    /// <summary>The screen line where the sky ends and the clear colour starts: 80081e00 writes the immediate of
    /// 80081e08 into both draw environments.</summary>
    public int Horizon()=>Immediate(0x80081e08,2);

    /// <summary>80074a78..80074aa4: after the hidden-part list (80074a18), the Gear whose id equals the immediate of
    /// 80074a7c also hides the object of the node pointer at 0x34($a3) / 4 (bone 13).</summary>
    public (int Gear, int Bone) ExtraHiddenPart()
    {
        uint load=Word(0x80074a88);
        if (Word(0x80074a78)!=0x90830909 || Word(0x80074a80)>>16!=0x1462 || load>>16!=0x8ce2 || (load&3)!=0) throw new InvalidDataException("Unexpected Battling hidden-part rule.");
        return (Immediate(0x80074a7c,2),(int)(load&0xffff)/4);
    }

    public const int GlyphCount=43;

    /// <summary>HUD font table 80091230: 43 glyphs {u, v, width, height} in TIM 14.</summary>
    public BattlingGlyph[] Glyphs()
    {
        var bytes=Bytes(0x80091230,GlyphCount*4); var glyphs=new BattlingGlyph[GlyphCount];
        for (int index=0;index<glyphs.Length;index++) glyphs[index]=new(bytes[index*4],bytes[index*4+1],bytes[index*4+2],bytes[index*4+3]);
        return glyphs;
    }

    /// <summary>
    /// 8007e8ac: the glyph of a character. '0'..'9' are glyphs 0..9 (c - 0x30) and 'A'..'Z' 10..35 (c - 0x37);
    /// characters 0x20..0x3a otherwise dispatch through the jump table 8006fe1c, whose cases load the glyph with
    /// `ori $a0, $zero, n` in the delay slot of `j 8007e93c`, or skip the character (8007e934, no glyph). Every
    /// other character has no glyph. Returns -1 for none.
    /// </summary>
    public Dictionary<char,int> GlyphLookup()
    {
        if (Word(0x8007e8ac)!=0x2483ffd0 || Word(0x8007e8b0)!=0x2c62000a || Word(0x8007e8c4)!=0x2c42001a || Word(0x8007e8d4)!=0x2484ffc9 || Word(0x8007e8d8)!=0x2c62001b) throw new InvalidDataException("Unexpected Battling glyph lookup.");
        var lookup=new Dictionary<char,int>();
        for (int digit=0;digit<10;digit++) lookup[(char)('0'+digit)]=digit;
        for (int letter=0;letter<26;letter++) lookup[(char)('A'+letter)]=10+letter;
        for (int code=0x20;code<0x20+27;code++)
        {
            if (lookup.ContainsKey((char)code)) continue;
            uint target=Word(0x8006fe1c+(uint)(code-0x20)*4);
            if (target==0x8007e934) continue;
            uint jump=Word(target), load=Word(target+4);
            if (jump!=0x0801fa4f || load>>16!=0x3404 || (load&0xffff)>=GlyphCount) throw new InvalidDataException("Unexpected Battling glyph lookup case.");
            lookup[(char)code]=(int)(load&0xffff);
        }
        return lookup;
    }

    /// <summary>The 16 name-plate colours 800868e0 uploads from 80091814.</summary>
    public ushort[] NameplateClut()
    {
        var bytes=Bytes(0x80091814,32); var clut=new ushort[16];
        for (int index=0;index<16;index++) clut[index]=BinaryPrimitives.ReadUInt16LittleEndian(bytes[(index*2)..]);
        return clut;
    }

    /// <summary>Corner-UV table 80091934 of the terrain renderer 80072d18: four rows (tile orientations) of the texel
    /// offsets (u, v) of corners 0 (x, z), 1 (x+1, z), 2 (x, z+1), 3 (x+1, z+1).</summary>
    public byte[] CornerTable()
    {
        var table=Bytes(0x80091934,32).ToArray();
        foreach (byte value in table) if (value is not (0 or 15)) throw new InvalidDataException("Invalid Battling terrain corner table.");
        return table;
    }

    // ---- data files ----------------------------------------------------------------------------------------------

    /// <summary>The rule file (8008550c): two sections; the second (stored at 80092874) holds one 0x20-byte record per
    /// Gear.</summary>
    public byte[] RuleRecords()
    {
        var rules=DataFile(RulesFile);
        if (rules.Length<16) throw new InvalidDataException("Truncated Battling rule file.");
        uint count=BinaryPrimitives.ReadUInt32LittleEndian(rules), first=BinaryPrimitives.ReadUInt32LittleEndian(rules.AsSpan(4)), second=BinaryPrimitives.ReadUInt32LittleEndian(rules.AsSpan(8)), end=BinaryPrimitives.ReadUInt32LittleEndian(rules.AsSpan(12));
        if (count!=2 || first>second || second>end || end>rules.Length || end-second!=GearCount*RuleRecordSize) throw new InvalidDataException("Unexpected Battling rule file layout.");
        return rules[(int)second..(int)end];
    }

    /// <summary>The rule file's first section, stored at 80092880 (8008553c): the message block the tutorial and the
    /// scripted bout open through 80033728 (u32 at +4.. a u16 table of message offsets from the block start).</summary>
    public byte[] Messages()
    {
        var rules=DataFile(RulesFile);
        uint first=BinaryPrimitives.ReadUInt32LittleEndian(rules.AsSpan(4)), second=BinaryPrimitives.ReadUInt32LittleEndian(rules.AsSpan(8));
        if (first>=second || second>rules.Length) throw new InvalidDataException("Unexpected Battling rule file layout.");
        return rules[(int)first..(int)second];
    }

    /// <summary>The script programs of the program's script machine 8007107c: the lesson table 8009105c (10 pointers)
    /// and the scripted bout's event 800910c4 (800720e8). Scripts run from the program image at these addresses.</summary>
    public uint Lesson(int index)
    {
        if ((uint)index>=10) throw new ArgumentOutOfRangeException(nameof(index));
        return Word(0x8009105c+(uint)index*4);
    }
    public const uint EventScript=0x800910c4;

    /// <summary>The terrain file (id 4, unpacked into 800928dc by 800854e8) as the load 80082138 leaves it.</summary>
    public BattlingTerrain Terrain()
    {
        var data=DataFile(TerrainFile);
        if (data.Length<BattlingTerrain.CellCount*4) throw new InvalidDataException("Truncated Battling terrain.");
        var words=new uint[BattlingTerrain.CellCount];
        for (int cell=0;cell<words.Length;cell++)
        {
            words[cell]=BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(cell*4));
            if ((words[cell]&0x0c000000)!=0) throw new InvalidDataException("A Battling terrain cell uses an unread bit.");
        }
        return new BattlingTerrain(words);
    }

    public const int CommonTextureCount=36;

    /// <summary>The common texture archive (id 5, unpacked at 80085560): u32 count (36), u32 offsets, then TIMs.</summary>
    public PsxTim[] CommonTextures()
    {
        var archive=DataFile(TexturesFile);
        var offsets=ResourceContainer.Offsets(archive,CommonTextureCount,CommonTextureCount);
        if (offsets.Length!=CommonTextureCount) throw new InvalidDataException("Unexpected Battling texture archive.");
        var tims=new PsxTim[offsets.Length];
        for (int index=0;index<tims.Length;index++) tims[index]=PsxTim.Read(archive,offsets[index]);
        return tims;
    }
}

/// <summary>
/// One Gear file (dirs[0x31], id Gear + 2) split the way the relocation 8008af6c reads its ten u32 offsets: +0x00
/// skeleton (8008b38c: u32 count, 16-byte bones {s16 parent, s16 model block, s16 rotation[3], s16 translation[3]}),
/// +0x04 the kernel model pack, +0x08 motions (u32 count 48, u32 offsets), +0x0c texture uploads, +0x10 the
/// parameter block, +0x14 one u16 per animation slot, +0x18 fifteen 4-byte combo records, +0x20 the HUD images.
/// </summary>
public sealed class BattlingGearFile
{
    public const int Slots=48, ComboRecords=15, ParameterHeader=0x34;
    public readonly int Gear;
    public readonly byte[] Data;
    public readonly int Skeleton, ModelPack, Motions, Textures, Parameters, SlotWords, Combos, Images;
    /// <summary>The ends of the model pack and of the parameter block: the next part of the file.</summary>
    public readonly int ModelPackEnd, ParametersEnd;
    public readonly int ModelBlocks;
    public readonly BattlingBone[] Bones;
    /// <summary>Each bone's model block, -1 for none.</summary>
    public readonly int[] BoneModels;

    public BattlingGearFile(int gear, byte[] data)
    {
        Gear=gear; Data=data;
        if (data.Length<0x28) throw new InvalidDataException($"Battling Gear {gear}: truncated file.");
        var header=new int[10];
        for (int index=0;index<10;index++) header[index]=(int)U32(index*4);
        (Skeleton,ModelPack,Motions,Textures,Parameters,SlotWords,Combos,Images)=(header[0],header[1],header[2],header[3],header[4],header[5],header[6],header[8]);
        if (header[7]!=0 || header[9]!=0) throw new InvalidDataException($"Battling Gear {gear}: unexpected file header.");
        foreach (int offset in new[] { Skeleton,ModelPack,Motions,Textures,Parameters,SlotWords,Combos,Images }) if (offset<0x28 || offset>=data.Length) throw new InvalidDataException($"Battling Gear {gear}: a part lies outside the file.");
        int Next(int start) { int end=data.Length; foreach (int offset in header) if (offset>start && offset<end) end=offset; return end; }
        ModelPackEnd=Next(ModelPack); ParametersEnd=Next(Parameters);
        int bones=(int)U32(Skeleton);
        if (bones is <1 or >255 || Skeleton+4+bones*16>data.Length) throw new InvalidDataException($"Battling Gear {gear}: invalid skeleton.");
        ModelBlocks=(int)U32(ModelPack);
        Bones=new BattlingBone[bones]; BoneModels=new int[bones];
        for (int index=0;index<bones;index++)
        {
            int at=Skeleton+4+index*16;
            short parent=S16(at), block=S16(at+2);
            if (parent<-1 || parent>=bones || parent==index || block<-1 || block>=ModelBlocks) throw new InvalidDataException($"Battling Gear {gear}: invalid bone {index}.");
            Bones[index]=new BattlingBone { Parent=parent,RotationX=S16(at+4),RotationY=S16(at+6),RotationZ=S16(at+8),TranslationX=S16(at+10),TranslationY=S16(at+12),TranslationZ=S16(at+14) };
            BoneModels[index]=block;
        }
        if (U32(Motions)!=Slots) throw new InvalidDataException($"Battling Gear {gear} does not have 48 motion slots.");
    }

    uint U32(int at)=>at>=0 && at+4<=Data.Length?BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan(at)):throw new InvalidDataException($"Battling Gear {Gear}: read at {at:#x} leaves the file.");
    ushort U16(int at)=>at>=0 && at+2<=Data.Length?BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan(at)):throw new InvalidDataException($"Battling Gear {Gear}: read at {at:#x} leaves the file.");
    short S16(int at)=>(short)U16(at);

    /// <summary>The motion offset (from the file start) of an animation slot.</summary>
    public int MotionOffset(int slot)=>(int)U32(Motions+4+slot*4);
    /// <summary>The slot word: low byte blend frames (80074cbc), high byte rate (80074d04).</summary>
    public ushort SlotWord(int slot)=>U16(SlotWords+slot*2);
    /// <summary>Combo record n: {attack (animation - 0x12, 0 none), lunge, trail, class} (80077be8, 80077c10, 80074164, 80084e68).</summary>
    public ReadOnlySpan<byte> Combo(int state)=>Data.AsSpan(Combos+state*4,4);
    /// <summary>The parameter block (fighter +0x8fc).</summary>
    public ReadOnlySpan<byte> ParameterBlock=>Data.AsSpan(Parameters,ParametersEnd-Parameters);
    /// <summary>The model pack (kernel model format) with the rest of the file after it.</summary>
    public byte[] ModelPackData=>Data[ModelPack..];
    /// <summary>The texture part: u32 count, u32 offsets, 0x1100 / 0x1101 upload records.</summary>
    public byte[] TextureData=>Data[Textures..];

    static readonly int[] ChannelOrder=[3,4,5,6,7,8];

    /// <summary>
    /// One motion as the stepper 8008b730 plays it, expanded. Header s16 frames, s16 0, s16 constants, s16 tracks; then
    /// constants {u8 channel | 0x80, u8 bone, s16 value} and tracks {u8 channel, u8 bone, u16 stream offset from the
    /// motion}. Channels 3..5 are the node rotation words, 6..8 its translation (jump tables 800706e8 / 80070700). A track
    /// starts at 0 and adds its current delta every frame (8008b8b8..8008b948): a byte below 0x80 is a 7-bit signed
    /// delta, 0x80..0xbf repeats the current delta for this and the next (byte &amp; 0x3f) frames, 0xc0..0xff starts a
    /// 14-bit delta whose high part is the next signed byte. Entry f of the result holds what the stepper has written
    /// once its counter is f + 1: frames x bones x (rotation x, y, z, translation x, y, z).
    /// </summary>
    public BattlingMotionClip Motion(int offset)
    {
        if (offset<0 || offset+8>Data.Length) throw new InvalidDataException($"Battling Gear {Gear}: a motion lies outside the file.");
        int frames=S16(offset), zero=S16(offset+2), constants=S16(offset+4), tracks=S16(offset+6), bones=Bones.Length;
        if (frames<1 || zero!=0 || constants<0 || tracks<0 || offset+8+4*(constants+tracks)>Data.Length) throw new InvalidDataException($"Battling Gear {Gear}: invalid motion header at {offset:#x}.");
        if (constants+tracks!=6*bones) throw new InvalidDataException($"Battling Gear {Gear}: a motion must drive six channels of every bone.");
        var values=new short[frames*bones*6]; var driven=new bool[bones*6];
        for (int index=0;index<constants+tracks;index++)
        {
            int at=offset+8+4*index; byte channel=Data[at], bone=Data[at+1]; ushort word=U16(at+2);
            bool constant=index<constants;
            int column=Array.IndexOf(ChannelOrder,channel&0x7f);
            if ((channel&0x80)!=0!=constant || column<0 || bone>=bones) throw new InvalidDataException($"Battling Gear {Gear}: unknown motion channel.");
            int slot=bone*6+column;
            if (driven[slot]) throw new InvalidDataException($"Battling Gear {Gear}: a motion animates a channel twice.");
            driven[slot]=true;
            if (constant) { for (int frame=0;frame<frames;frame++) values[frame*bones*6+slot]=(short)word; continue; }
            int cursor=offset+word, repeat=0, delta=0; short value=0;
            for (int frame=0;frame<frames;frame++)
            {
                if (repeat>0) repeat--;
                else
                {
                    if (cursor>=Data.Length) throw new InvalidDataException($"Battling Gear {Gear}: truncated motion track.");
                    byte code=Data[cursor++];
                    if (code<0x80) delta=(code&0x40)!=0?code-0x80:code;
                    else if (code<0xc0) repeat=code&0x3f;
                    else
                    {
                        if (cursor>=Data.Length) throw new InvalidDataException($"Battling Gear {Gear}: truncated motion track.");
                        delta=(code&0x3f)|(sbyte)Data[cursor++]<<6;
                    }
                }
                value=unchecked((short)(value+delta));
                values[frame*bones*6+slot]=value;
            }
        }
        return new BattlingMotionClip { Frames=frames,Values=values };
    }

    /// <summary>The integer vertices of model block <paramref name="block"/> (header pack + 0x10 + block * 0x38: u16
    /// count at +2, vertex offset at +8 from the pack, eight bytes a vertex).</summary>
    (int At, int Count) BlockVertices(int block)
    {
        int header=ModelPack+0x10+block*0x38;
        if (block<0 || header+0x38>Data.Length) throw new InvalidDataException($"Battling Gear {Gear}: model block {block} lies outside the file.");
        int count=U16(header+2), at=ModelPack+(int)U32(header+8);
        if (at+count*8>Data.Length) throw new InvalidDataException($"Battling Gear {Gear}: truncated model vertices.");
        return (at,count);
    }

    /// <summary>
    /// The point 80073b7c transforms by a bone's world matrix, in that bone's space. Vertex 0, or a bone without a model
    /// object, is the bone origin (80073b9c..80073bac); otherwise the 1-based vertex of the bone's model block, read at
    /// vertices + vertex * 8 - 8 with no bound (80073c00..80073c0c). A record that addresses a word next to the array
    /// still reads model pack data: the kernel's relocation 8002c3e8 rewrites only the block headers and the shape
    /// tables of header +0x1c, so the read is taken from the file when no block of the pack has a shape table.
    /// </summary>
    /// <remarks>
    /// Perfect Works Build's rebalanced Gear files hold joints the machine resolves from memory Xeno does not model: Gear 20
    /// slot 21 record 17ch names vertex 1800h of bone 65 (read past the file's end, in the kernel heap), Gear 18 slot 20
    /// record beh vertex -237 of bone 26 and Gear 30 slot 21's first entry (record 1eh, inside the parameter header) bone 192 of
    /// 40 (a node pointer past the skeleton's table). The build states no intent for them, so a vertex outside the file's model
    /// data is the bone's origin and a bone outside the skeleton is the root's origin.
    /// </remarks>
    public BattlingJoint Joint(int bone, int vertex)
    {
        if ((uint)bone>=(uint)Bones.Length) return new BattlingJoint { Bone=0,Vertex=0 };
        var joint=new BattlingJoint { Bone=(byte)bone,Vertex=(short)vertex };
        int block=BoneModels[bone];
        if (vertex==0 || block<0) return joint;
        var (at,count)=BlockVertices(block);
        int address=at+(vertex-1)*8;
        if (vertex<1 || vertex>count)
        {
            for (int index=0;index<ModelBlocks;index++) if (U32(ModelPack+0x10+index*0x38+0x1c)!=0) throw new InvalidDataException($"Battling Gear {Gear}: a joint vertex lies outside its model block.");
            // Unbounded, the read stays in the relocated file from the pack's vertex data to the file's end; the block headers
            // before it hold relocated pointers and the heap follows the file.
            if (address<ModelPack+0x10+ModelBlocks*0x38 || address>Data.Length-6) return joint with { Vertex=0 };
        }
        joint.X=S16(address); joint.Y=S16(address+2); joint.Z=S16(address+4);
        return joint;
    }

    /// <summary>
    /// One animation event record of the parameter block (jump table 8006fc18 on its first byte): 0 hit or shot
    /// {0, kind, bone A, bone B, s16 vertex A, s16 vertex B} (800740e4), 1 sounds {1, -, s1, s2} (80074800), 2 effect
    /// {2, effect, bone A, bone B, vA, vB} (80073f34), 3 snap (80074898), 4 hide part {4, bone} (800748a8), 5 show part
    /// {5, bone} (800748e8).
    /// </summary>
    public BattlingEventRecord EventRecord(int offset)
    {
        var block=ParameterBlock;
        if (offset<0 || offset>=block.Length) throw new InvalidDataException($"Battling Gear {Gear}: an event record lies outside the parameter block.");
        byte kind=block[offset];
        int size=kind switch { 0 or 2=>8,1=>4,3=>1,4 or 5=>2,_=>throw new InvalidDataException($"Battling Gear {Gear}: unknown event record {kind}.") };
        if (offset+size>block.Length) throw new InvalidDataException($"Battling Gear {Gear}: truncated event record.");
        var record=new BattlingEventRecord { Kind=(BattlingEventKind)kind };
        switch (kind)
        {
            case 0: case 2:
                record.Value=block[offset+1];
                record.A=Joint(block[offset+2],BinaryPrimitives.ReadInt16LittleEndian(block[(offset+4)..]));
                record.B=Joint(block[offset+3],BinaryPrimitives.ReadInt16LittleEndian(block[(offset+6)..]));
                break;
            case 1: record.FirstSound=block[offset+2]; record.SecondSound=block[offset+3]; break;
            case 4: case 5:
                record.Value=block[offset+1];
                if (record.Value>=Bones.Length) throw new InvalidDataException($"Battling Gear {Gear}: a part event names a missing bone.");
                break;
        }
        return record;
    }

    /// <summary>The event list of animation slot n (walker 80074678): it starts at block + s16[block + 0x34 + n * 2]
    /// (0: no list, 800746ec); entries {u8 first frame, u8 last frame, s16 record offset}, first byte 0xff ends it.</summary>
    public BattlingEventEntry[] Events(int slot)
    {
        var block=ParameterBlock;
        if (block.Length<ParameterHeader+2*Slots) throw new InvalidDataException($"Battling Gear {Gear}: truncated parameter block.");
        int start=BinaryPrimitives.ReadInt16LittleEndian(block[(ParameterHeader+slot*2)..]);
        if (start==0) return [];
        if (start<ParameterHeader+2*Slots) throw new InvalidDataException($"Battling Gear {Gear}: an event list lies outside the parameter block.");
        var entries=new List<BattlingEventEntry>();
        for (int cursor=start;;cursor+=4)
        {
            if (cursor>=block.Length) throw new InvalidDataException($"Battling Gear {Gear}: unterminated event list.");
            if (block[cursor]==0xff) break;
            if (cursor+4>block.Length) throw new InvalidDataException($"Battling Gear {Gear}: truncated event entry.");
            byte first=block[cursor], last=block[cursor+1];
            if (last<first) throw new InvalidDataException($"Battling Gear {Gear}: an event entry ends before it starts.");
            entries.Add(new(first,last,EventRecord(BinaryPrimitives.ReadInt16LittleEndian(block[(cursor+2)..]))));
        }
        return entries.ToArray();
    }

    /// <summary>The HUD images (80084eb4..80084fac): +0 256-colour CLUT, +0x200 the 22x22 8-bpp icon (11 words a row),
    /// +0x3e4 the 64x8 4-bpp name plate (16 words a row).</summary>
    public (ushort[] Clut, byte[] Icon, byte[] Plate) HudImages()
    {
        if (Images+0x4e4>Data.Length) throw new InvalidDataException($"Battling Gear {Gear}: truncated HUD images.");
        var clut=new ushort[256]; for (int index=0;index<256;index++) clut[index]=U16(Images+index*2);
        var icon=Data.AsSpan(Images+0x200,22*22).ToArray();
        var plate=new byte[64*8];
        for (int row=0;row<8;row++) for (int column=0;column<64;column++) plate[row*64+column]=(byte)(Data[Images+0x3e4+row*32+column/2]>>(column%2*4)&15);
        return (clut,icon,plate);
    }
}
