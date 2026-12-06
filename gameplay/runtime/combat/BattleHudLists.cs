// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Xeno.Disc;
using Xeno.Menu;

namespace Xeno.Combat;

/// <summary>
/// The battle's Item list as the battle overlay builds and links it, as GPU packets into the HUD's order-table entry. The
/// builders write the primitives of the list block ([work + 10000h - 5dd0h], 670h bytes, <see cref="Block"/>) and the glyph
/// pools of the HUD work area, and the VRAM the primitives sample; every frame 80073f08 links the pools, 800745ec links the
/// block's primitives by the list kind (work2 + b7h) and 80073fb8 links the windows 0..3. Each primitive is double-buffered
/// (two copies 28h apart); a builder writes the copy of the frame's buffer index (800ccb34) and keeps that index for the link.
/// <list type="bullet">
/// <item>801e5e78 (interface set-up): the ten digit images 800c3e5c (8008ac00(4): text 800338d8(d) rendered by 80034eac into
/// 6-word rows).</item>
/// <item>8008f6e4 / 8008fa60: windows built (<see cref="BattleWindowFrame"/>) and shown (work2 + b0h + window), closed.</item>
/// <item>80077610: the list block cleared and its primitives set up (80077074 -&gt; 80076d58: POLY_FT4, colour 80h, opaque,
/// raw, the page of one of four texture strips, the CLUT of plane 0 or 1).</item>
/// <item>80076ea4: the label strips (system texts 0ah + i plane 0 and 15h + i plane 1, i &lt; 11, at (3deh, 10dh + dh * i), their
/// entries 800d2f68 + 4 * k: width, plane, u 78h, v dh * (k mod 11 + 1)) and the digits at (3deh + 2 * d, 100h).</item>
/// <item>8008fc1c: the scroll bar (pool work + 1e68h: glyph 65h per step, 64h at the top, 64h mirrored at the bottom).</item>
/// <item>8008fe18: the 32 name strips (Item s at plane 0, Item s + 16 at plane 1 of strip s, at (380h + 1eh * (s &amp; 1), 100h
/// + dh * (s / 2))), each strip's four count digits at (3c0h + 10h * (s &amp; 1) + 0/2/4/6, same row); then (after its yield)
/// the list shown: +669h and work2 + b7h = 2.</item>
/// <item>8009080c: the selected Item's name and count (80090310: +140h, +190h), its description (8009070c: +280h, text
/// [800d329c] at (3c0h, 0)) and its target and range labels (800904a0: +320h, +370h).</item>
/// <item>8009023c / 8009093c / 80090b90: the scroll dots (pool work + ba8h), the list's four row primitives (+0, +50h, +a0h,
/// +f0h) at the scroll's rows, the cursor glyph e0h + pointer (pool work + 27c8h).</item>
/// <item>8008bc40: the pools hidden, windows 0 and 1 hidden, the list kind cleared.</item>
/// </list>
/// </summary>
/// <summary>What the technique list (80091064, 80091d38) reads of the slot taking its turn: the character (800d2d24 + slot), mounted
/// (800d32a1 + 8 * slot), the learned word (8006ecf6, mounted 8006ecfa, + 20h * character), the slot's technique records (on
/// foot battle bank part 4 + character at 800cdd40 + 5f0h * slot, entries k + 16h; mounted the Gear's part 16 + Gear at
/// 800cef10 + 690h * slot, entries k + 15h; 28h bytes: +0 descriptor, +13h cost, +14h power), the entity's loadout (+56h),
/// Gear (+a0h), EP (+50h, +52h) and ether (+5bh), and the descriptions 8007fd38 read (directory 35 file -1, mounted 0).</summary>
public readonly record struct BattleHudTechniques(int Character, bool Mounted, int Learned, byte[] Records, int Loadout, int Gear, int Ep, int MaxEp, int Ether, byte[] Lines);

/// <summary>What the Special Options (800930ac, 800939cc) read of the slot: the pilot's word (8006ed0e + 20h * character), the
/// slot's command flags (entity +7ah), the Gear (+a0h) and its records (part 16 + Gear at 800cef10 + 690h * slot: option k is
/// entry 25h + k, +0 descriptor, +24h fuel cost) and the descriptions 8007fe3c read (directory 35 file 1).</summary>
public readonly record struct BattleHudOptions(int Learned, int Disabled, int Gear, byte[] Records, byte[] Lines);

public sealed partial class BattleHudLists
{
    public const int BlockSize = 0x670, Windows = 4, Places = 48;
    /// <summary>The Item records (directory 12 file 1 part 2 at 800d2200: 10h bytes each, the descriptor at +4) and the Item
    /// descriptions (part 15, [800d329c]).</summary>
    public const int RecordsPart = 2, DescriptionsPart = 15, ItemNamesBank = 22, LabelsBank = 18;
    private const int NameStripX = 0x380, DigitStripX = 0x3c0, StripY = 0x100, LabelStripX = 0x3de, Rows = LabelRaster.Rows;
    private readonly BattleHudSource _source;
    private readonly Func<int> _buffer;
    private readonly BattleWindowFrame _frame;
    private readonly byte[] _descriptions;
    private readonly int[] _descriptors = new int[Places];
    private readonly ushort[][] _digits = new ushort[10][];
    private readonly byte[] _labels = new byte[22 * 4];
    private readonly IReadOnlyList<MenuPacket>?[] _windows = new IReadOnlyList<MenuPacket>?[Windows];
    private readonly bool[] _windowShown = new bool[Windows];
    private readonly List<MenuPacket> _dots = new(16), _bar = new(32), _cursor = new(4);
    private bool _dotsShown, _barShown, _cursorShown;

    /// <summary>The list block's bytes as the builders leave them.</summary>
    public byte[] Block { get; } = new byte[BlockSize];
    /// <summary>work2 + b7h: the list linked by 800745ec (2 the Item list; 0 none).</summary>
    public int Kind { get; private set; }

    /// <param name="buffer">The frame's buffer index (800ccb34).</param>
    public BattleHudLists(BattleHudSource source, Func<int> buffer)
    {
        _source = source; _buffer = buffer; _frame = new BattleWindowFrame(source.Glyphs);
        var banks = ResourceContainer.Split(source.Disc.DirectoryFile(BattleInterfaceSource.CombatDirectory, BattleInterfaceSource.CombatFile), maxCount: 1024);
        var records = XenoDisc.Unpack(banks[RecordsPart]);
        if (records.Length < Places * 16) throw new InvalidDataException("Truncated Item records (800d2200).");
        for (int item = 0; item < Places; item++) _descriptors[item] = BinaryPrimitives.ReadUInt16LittleEndian(records.AsSpan(item * 16 + 4));
        _descriptions = XenoDisc.Unpack(banks[DescriptionsPart]);
        // 800c3468: the learned word's mask of each technique (80089c6c).
        var overlay = new BattleOverlayTables(source.Disc);
        for (int k = 0; k < 16; k++) _masks[k] = (ushort)overlay.Half(0x800c3468 + (uint)k * 2);
        uint[] flags = [0x800c324e, 0x800c3250, 0x800c3252, 0x800c323a];
        for (int k = 0; k < 4; k++) _optionFlags[k] = (ushort)overlay.Half(flags[k]);
        // 801e5e78: digit d is 800338d8(d) rendered by 80034eac(text, buffer, 2, plane 0) into 8008ac00(4)'s buffer.
        for (int digit = 0; digit < 10; digit++)
        {
            var strip = new ushort[7 * Rows];
            Render(System(LabelsBank, digit), strip, 2, 0);
            _digits[digit] = strip;
        }
    }

    private byte[]? System(int bank, int entry) => BattleInterfaceSource.Entry(_source.System[bank], entry, _source.Font.Lead);

    /// <summary>80034eac(text, buffer, n, plane): rows of (n | 1) + 3 words, characters up to (n | 1) * 4 pixels; the width
    /// as the callers keep it (a byte).</summary>
    private int Render(byte[]? text, Span<ushort> strip, int n, int plane) =>
        text == null ? 0 : LabelRaster.Render(_source.Font, text, _source.Disc, strip, (n | 1) + 3, plane, (n | 1) * 4) & 0xff;

    // ---- the list block's primitives (POLY_FT4, 28h bytes; two copies by buffer index) ----

    private void Half(int at, int value) => BinaryPrimitives.WriteInt16LittleEndian(Block.AsSpan(at), (short)value);
    private int Slot(int prim, int buffer) => prim + 0x28 * buffer;

    /// <summary>80076d58(prim, plane, strip): both copies: SetPolyFT4, colour 80h, opaque, raw; the page of strip 0 (380h, 0),
    /// 1 (380h, 100h), 2 (3c0h, 100h) or 3 (3c0h, 0); the CLUT 800595d4 (plane 0) or 80059414 (plane 1).</summary>
    private void Prepare(int prim, int plane, int strip)
    {
        for (int at = prim; at < prim + 0x50; at += 0x28)
        {
            Block[at + 3] = 9; Block[at + 7] = 0x2d; Block[at + 4] = Block[at + 5] = Block[at + 6] = 0x80;
            var (x, y) = strip switch { 0 => (0x380, 0), 1 => (0x380, 0x100), 2 => (0x3c0, 0x100), 3 => (0x3c0, 0), _ => throw new ArgumentOutOfRangeException(nameof(strip)) };
            Half(at + 0x16, MenuPacket.Page(0, 0, x, y));
            Half(at + 0xe, plane != 0 ? BattleHudLabels.OddClut : BattleHudLabels.EvenClut);
        }
    }

    /// <summary>80076c78(prim, x, y, u, v, w): a 13-row quad at (x, y), w wide, texels from (u, v).</summary>
    private void Line(int at, int x, int y, int u, int v, int width) => Quad(at, x, y, u, v, width & 0xff, Rows);

    /// <summary>80076ce8(prim, x, y, u, v, w, h).</summary>
    private void Quad(int at, int x, int y, int u, int v, int width, int height)
    {
        Half(at + 8, x); Half(at + 0xa, y); Half(at + 0x10, x + width); Half(at + 0x12, y);
        Half(at + 0x18, x); Half(at + 0x1a, y + height); Half(at + 0x20, x + width); Half(at + 0x22, y + height);
        Block[at + 0xc] = (byte)u; Block[at + 0xd] = (byte)v; Block[at + 0x14] = (byte)(u + width); Block[at + 0x15] = (byte)v;
        Block[at + 0x1c] = (byte)u; Block[at + 0x1d] = (byte)(v + height); Block[at + 0x24] = (byte)(u + width); Block[at + 0x25] = (byte)(v + height);
    }

    private MenuPacket Packet(int at)
    {
        var words = new uint[9];
        for (int i = 0; i < 9; i++) words[i] = BinaryPrimitives.ReadUInt32LittleEndian(Block.AsSpan(at + 4 + 4 * i));
        return new MenuPacket(words);
    }

    private bool Flag(int offset) => Block[offset] != 0;

    // ---- the builders ----

    /// <summary>8008f6e4(window, x, y, w, h): the window built while the HUD mode is <paramref name="hudMode"/> and shown.</summary>
    public void Window(int window, int x, int y, int width, int height, int hudMode)
    {
        Check(window);
        _windows[window] = _frame.Build(x, y, width, height, hudMode); _windowShown[window] = true;
    }

    /// <summary>8008fa60(window): the window hidden.</summary>
    public void Close(int window) { Check(window); _windowShown[window] = false; }

    private static void Check(int window) { if ((uint)window >= Windows) throw new ArgumentOutOfRangeException(nameof(window), $"Window {window} is not one of the lists' (0..3)."); }

    /// <summary>8008bc40(keep) (<paramref name="windows"/> 2; 8008b108, the technique list's, 4): the pools (work2 + 9ch..9eh)
    /// and windows 0 and 1 (0..3) hidden, the list kind cleared (the command
    /// ring's flag work2 + cbh comes back unless <paramref name="keep"/>, the caller's).</summary>
    public void Hide(int windows = 2)
    {
        _dotsShown = _barShown = _cursorShown = false;
        for (int window = 0; window < windows; window++) _windowShown[window] = false;
        Kind = 0;
    }

    /// <summary>8008bc98 (the Items, kind 2, windows 0 and 1), 8008b168 (the techniques, kind 1, windows 0..3), 8008cd28 (the
    /// Special Options, kind 4, windows 0..2): a target choice cancelled, the list comes back as it was left: the pools
    /// (work2 + 9ch..9eh) and the windows shown, the list kind set; nothing is built again.</summary>
    public void Reshow(int windows, int kind)
    {
        _dotsShown = _barShown = _cursorShown = true;
        for (int window = 0; window < windows; window++) _windowShown[window] = true;
        Kind = kind;
    }

    /// <summary>80077610: the list block cleared and its primitives set up (80077074).</summary>
    public void Allocate()
    {
        Array.Clear(Block);
        // 80077074: +669h, +66bh, +66dh cleared; the primitives (offset, plane, strip).
        (int Prim, int Plane, int Strip)[] prims =
        [
            (0, 0, 1), (0x50, 0, 1), (0xa0, 0, 2), (0xf0, 0, 2), (0x140, 0, 1), (0x190, 0, 2), (0x1e0, 0, 2), (0x230, 0, 2),
            (0x280, 0, 3), (0x2d0, 1, 3), (0x320, 0, 2), (0x370, 1, 2), (0x3c0, 0, 2), (0x410, 0, 2), (0x460, 0, 2), (0x4b0, 0, 2),
            (0x500, 0, 2), (0x550, 0, 2),
        ];
        foreach (var (prim, plane, strip) in prims) Prepare(prim, plane, strip);
    }

    /// <summary>80076ea4: the label strips and their entries (800d2f68), then the digits at (3deh + 2 * d, 100h).</summary>
    public void Labels()
    {
        var strip = new ushort[0x1e * Rows];
        for (int i = 0; i < 11; i++)
        {
            Array.Clear(strip);
            int first = Render(System(LabelsBank, 0xa + i), strip, 0x1b, 0);
            int second = Render(System(LabelsBank, 0x15 + i), strip, 0x1b, 1);
            _labels[4 * i] = (byte)first; _labels[4 * i + 1] = 0; _labels[4 * i + 2] = 0x78; _labels[4 * i + 3] = (byte)(Rows * (i + 1));
            _labels[4 * (11 + i)] = (byte)second; _labels[4 * (11 + i) + 1] = 1; _labels[4 * (11 + i) + 2] = 0x78; _labels[4 * (11 + i) + 3] = (byte)(Rows * (i + 1));
            _source.Vram.Write(LabelStripX, 0x10d + Rows * i, 0x1e, Rows, strip);
        }
        for (int digit = 0; digit < 10; digit++) _source.Vram.Write(LabelStripX + 2 * digit, StripY, 6, Rows, _digits[digit].AsSpan(0, 6 * Rows));
    }

    /// <summary>8008fc1c(x, top, bottom, y, steps): glyph 65h at (x, y + 8 * k) for each step, 64h at (x, top), 64h mirrored
    /// vertically at (x, bottom) (800263e4) into the pool at work + 1e68h; shown (work2 + 9dh).</summary>
    public void Bar(int x, int top, int bottom, int y, int steps)
    {
        _bar.Clear();
        for (int k = 0; k < steps; k++) _source.Glyphs.Emit(_bar.Add, 0x65, (short)x, (short)(y + 8 * k));
        _source.Glyphs.Emit(_bar.Add, 0x64, (short)x, (short)top);
        _source.Glyphs.EmitMirrored(_bar.Add, 0x64, (short)x, (short)bottom, 0x1000, false, true);
        _barShown = true;
    }

    /// <summary>8008fe18 from 8008fe68 (before its yield): a blank 3ch-word strip uploaded at (3c0h, 0); then per strip s of 32
    /// the names of places s (plane 0) and s + 16 (plane 1) at (380h + 1eh * (s &amp; 1), 100h + dh * (s / 2)), and the four count
    /// digits (tens of place s, its ones, tens of place s + 16, its ones; a zero tens or an empty place blank) at (3c0h + 10h
    /// * (s &amp; 1) + 2 * k, same row).</summary>
    /// <param name="items">800d2ce0: the Item of each place (0 empty).</param>
    /// <param name="counts">800d2cb0: each place's count.</param>
    private void WriteTwoDigits(int x, int row, int value, bool present, ReadOnlySpan<ushort> none)
    {
        _source.Vram.Write(x, row, 6, Rows, value / 10 != 0 ? _digits[value / 10].AsSpan(0, 6 * Rows) : none);
        _source.Vram.Write(x + 2, row, 6, Rows, present ? _digits[value % 10].AsSpan(0, 6 * Rows) : none);
    }

    public void Strips(ReadOnlySpan<int> items, ReadOnlySpan<int> counts)
    {
        if (items.Length != Places || counts.Length != Places) throw new ArgumentException("The battle's Item list has 48 places (800d2ce0, 800d2cb0).");
        var blank = new ushort[0x3c * Rows];
        _source.Vram.Write(DigitStripX, 0, 0x3c, Rows, blank);
        var strip = new ushort[0x1e * Rows];
        var none = blank.AsSpan(0, 6 * Rows);
        for (int s = 0; s < 32; s++)
        {
            Array.Clear(strip);
            if (items[s] != 0) Render(System(ItemNamesBank, items[s]), strip, 0x1b, 0);
            if (items[s + 16] != 0) Render(System(ItemNamesBank, items[s + 16]), strip, 0x1b, 1);
            int column = s & 1, row = StripY + Rows * (s >> 1);
            _source.Vram.Write(NameStripX + 0x1e * column, row, 0x1e, Rows, strip);
            int x = DigitStripX + 0x10 * column;
            if ((uint)counts[s] > 99 || (uint)counts[s + 16] > 99) throw new InvalidDataException("An Item count above 99 has no digits in the battle list.");
            WriteTwoDigits(x, row, counts[s], items[s] != 0, none);
            WriteTwoDigits(x + 4, row, counts[s + 16], items[s + 16] != 0, none);
        }
    }

    /// <summary>8008fe18 after its yield (800901ec): the list shown (+669h) and the Item list linked (work2 + b7h = 2).</summary>
    public void Show() { Block[0x669] = 1; Kind = 2; }

    /// <summary>8009080c(cursor, scroll, other): the selected place (2 * scroll + cursor) of the Item list (or the other list
    /// 800c3d70, with no description): its name and count rows (80090310), for an Item its description (8009070c) and labels
    /// (800904a0) shown (+66dh); +66ah the buffer, +66bh set.</summary>
    public void Select(int cursor, int scroll, ReadOnlySpan<int> items, bool other = false)
    {
        int place = 2 * (scroll & 0xff) + (cursor & 0xff), item = items[place];
        Block[0x66d] = 0;
        Selected(place);
        if (item != 0 && !other) { Description(item); Targets(item); Block[0x66d] = 1; }
        Block[0x66a] = (byte)_buffer(); Block[0x66b] = 1;
    }

    /// <summary>80090310: place p's name (+140h at (18h, 33h), 60h wide) and count (+190h at (84h, 33h), 10h wide) from the strips;
    /// a place past 16 reads plane 1 (row (p - 16) / 2, the odd CLUT into +140h, the digits' u + 10h).</summary>
    private void Selected(int place)
    {
        int b = _buffer(), plane = 0;
        if (place >= 0x11) { place -= 0x10; plane = 0x10; Half(Slot(0x140, b) + 0xe, BattleHudLabels.OddClut); }
        else Half(Slot(0x140, b) + 0xe, BattleHudLabels.EvenClut);
        int column = place & 1, v = Rows * (place >> 1) & 0xff;
        Line(Slot(0x140, b), 0x18, 0x33, 0x78 * column & 0xf8, v, 0x60);
        Line(Slot(0x190, b), 0x84, 0x33, (column << 6 | plane) & 0xd0, v, 0x10);
    }

    /// <summary>8009070c: the Item's description ([800d329c] entry) rendered into a 3ch-word strip uploaded at (3c0h, 0), shown
    /// by +280h at (30h, 42h) as wide as it is.</summary>
    private void Description(int item)
    {
        var strip = new ushort[0x3c * Rows];
        int width = Render(BattleInterfaceSource.Entry(_descriptions, item, _source.Font.Lead), strip, 0x39, 0);
        _source.Vram.Write(DigitStripX, 0, 0x3c, Rows, strip);
        Line(Slot(0x280, _buffer()), 0x30, 0x42, 0, 0, width);
    }

    /// <summary>800904a0: the Item's descriptor (800d2204 + 10h * Item): the target label (entry 9 for 4000h, 7 for 1000h,
    /// else 8) by +320h at (a8h, 33h), the range label (entry ch, dh, 15h for range 0, 1, 2) by +370h at (d0h, 33h), each with
    /// its entry's plane's CLUT.</summary>
    private void Targets(int item)
    {
        int descriptor = _descriptors[item], target = (descriptor & 0x4000) != 0 ? 9 : (descriptor & 0x1000) != 0 ? 7 : 8;
        int range = (descriptor & 0xf) switch { 0 => 0xc, 1 => 0xd, 2 => 0x15, _ => throw new InvalidDataException($"Item {item}'s range {descriptor & 0xf} has no label (800904a0 reads an unset register).") };
        int b = _buffer();
        foreach (var (prim, entry, x) in new[] { (0x320, target, 0xa8), (0x370, range, 0xd0) })
        {
            Line(Slot(prim, b), x, 0x33, _labels[4 * entry + 2], _labels[4 * entry + 3], _labels[4 * entry]);
            Half(Slot(prim, b) + 0xe, _labels[4 * entry + 1] != 0 ? BattleHudLabels.OddClut : BattleHudLabels.EvenClut);
        }
    }

    /// <summary>8009023c(y): nine glyphs 66h at (20h, 64h + 8 * i + y) into the pool at work + ba8h; shown (work2 + 9ch).</summary>
    public void Dots(int y)
    {
        _dots.Clear();
        for (int i = 0; i < 9; i++) _source.Glyphs.Emit(_dots.Add, 0x66, 0x20, (short)(0x68 + 8 * i + y - 4));
        _dotsShown = true;
    }

    /// <summary>8009093c(v): the four row primitives at the scroll's rows (v = dh * scroll; from 68h on plane 1, v - 68h, the
    /// odd CLUT, the digits' u + 10h): +0 the left names (30h, 60h), +50h the right names (b4h, 60h; u 78h), +a0h the left counts
    /// (98h, 60h), +f0h the right counts (11ch, 60h; u + 40h); 68h rows high; +668h the buffer.</summary>
    public void Scroll(int v)
    {
        int b = _buffer(), plane = 0, clut = BattleHudLabels.EvenClut;
        if (v >= 0x68) { v -= 0x68; clut = BattleHudLabels.OddClut; plane = 0x10; }
        Half(Slot(0, b) + 0xe, clut); Half(Slot(0x50, b) + 0xe, clut);
        v &= 0xff;
        Quad(Slot(0, b), 0x30, 0x60, 0, v, 0x60, 0x68);
        Quad(Slot(0x50, b), 0xb4, 0x60, 0x78, v, 0x60, 0x68);
        Quad(Slot(0xa0, b), 0x98, 0x60, plane, v, 0x10, 0x68);
        Quad(Slot(0xf0, b), 0x11c, 0x60, plane | 0x40, v, 0x10, 0x68);
        Block[0x668] = (byte)b;
    }

    /// <summary>80090b90(x, y, pointer): glyph e0h + pointer at (x, y) into the pool at work + 27c8h; shown (work2 + 9eh). The
    /// pointer steps (every third call, 4 down to 0) are the caller's (<see cref="BattleSelection.AdvanceTick"/>).</summary>
    public void Cursor(int x, int y, int pointer)
    {
        if ((uint)pointer > 4) throw new ArgumentOutOfRangeException(nameof(pointer), "The list cursor's pointer runs 4..0.");
        _cursor.Clear(); _source.Glyphs.Emit(_cursor.Add, 0xe0 + pointer, (short)x, (short)y);
        _cursorShown = true;
    }

    // ---- the technique list (8008b478, work2 + b7h = 1) ----

    private BattleHudTechniques _techniques;
    private readonly int[] _masks = new int[16];
    private int TechniqueEntry(int index) => 0x28 * (index + (_techniques.Mounted ? 0x15 : 0x16));
    /// <summary>80089c6c(word, k): the learned word against the mask 800c3468[k].</summary>
    private bool Learned(int index) => (uint)index < 16 && (_techniques.Learned & _masks[index]) != 0;

    /// <summary>80091064(slot) from 800910b4 (after 80077610, 80076ea4 and 8008fc1c; before its yield): per technique k of
    /// 16 its learned flag and cost (record k + 16h, or k + 15h mounted, byte +13h); the 3ch-word strip at (3c0h, 0) blanked;
    /// per technique a 1bh x 10h blank at (380h + 1eh * (k &amp; 1), 100h + 10h * (k / 2)), a learned one's name (system bank 20
    /// at loadout * 16 + k, mounted bank 48 at Gear * 16 + k) rendered and uploaded 2 rows down; for an even k the digit strip
    /// row blanked (3c0h, same row, 1bh x 10h); its cost's tens (when not 0) and ones (when learned) at (3c0h + 10h * (k &amp; 1)
    /// + 0/2, 2 rows down); then 80090e7c.</summary>
    public void Techniques(in BattleHudTechniques techniques)
    {
        _techniques = techniques;
        var blank = new ushort[0x3c * Rows];
        _source.Vram.Write(DigitStripX, 0, 0x3c, Rows, blank);
        var strip = new ushort[0x1e * Rows];
        var none = blank.AsSpan(0, 6 * Rows);
        for (int k = 0; k < 16; k++)
        {
            bool learned = Learned(k); int cost = learned ? techniques.Records[TechniqueEntry(k) + 0x13] : 0;
            int column = k & 1, row = StripY + 0x10 * (k >> 1);
            Array.Clear(strip);
            _source.Vram.Write(NameStripX + 0x1e * column, row, 0x1b, 0x10, blank.AsSpan(0, 0x1b * 0x10));
            if (learned)
            {
                Render(techniques.Mounted ? System(48, techniques.Gear * 16 + k) : System(20, techniques.Loadout * 16 + k), strip, 0x1b, 0);
                _source.Vram.Write(NameStripX + 0x1e * column, row + 2, 0x1e, Rows, strip);
            }
            if (column == 0) _source.Vram.Write(DigitStripX, row, 0x1b, 0x10, blank.AsSpan(0, 0x1b * 0x10));
            int x = DigitStripX + 0x10 * column;
            WriteTwoDigits(x, row + 2, cost, learned, none);
        }
        Points();
    }

    /// <summary>80090e7c: label 6 by +3c0h at (a8h, a6h), label 5 by +410h at (ech, c6h), the EP digits (80090c44), glyph 71h
    /// (the slash) at (118h, d1h) into +5a0h; +66ch the buffer.</summary>
    private void Points()
    {
        int b = _buffer();
        foreach (var (prim, entry, x, y) in new[] { (0x3c0, 6, 0xa8, 0xa6), (0x410, 5, 0xec, 0xc6) })
        {
            Line(Slot(prim, b), x, y, _labels[4 * entry + 2], _labels[4 * entry + 3], _labels[4 * entry]);
            Half(Slot(prim, b) + 0xe, _labels[4 * entry + 1] != 0 ? BattleHudLabels.OddClut : BattleHudLabels.EvenClut);
        }
        // 80090c44: EP (entity +50h) and its maximum (+52h): the tens (when not 0) by +460h / +500h, the ones by +4b0h / +550h,
        // 8 wide from the digits at (3deh + 2 * d, 100h).
        int Texel(int digit) => (digit * 8 + 0x78) & 0xf8;
        int ep = (ushort)_techniques.Ep, max = (ushort)_techniques.MaxEp;
        if (ep / 10 != 0) Line(Slot(0x460, b), 0x104, 0xc6, Texel(ep / 10), 0, 8);
        Line(Slot(0x4b0, b), 0x10c, 0xc6, Texel(ep % 10), 0, 8);
        if (max / 10 != 0) Line(Slot(0x500, b), 0x11c, 0xc6, Texel(max / 10), 0, 8);
        Line(Slot(0x550, b), 0x124, 0xc6, Texel(max % 10), 0, 8);
        var glyph = new List<MenuPacket>(1);
        _source.Glyphs.Emit(glyph.Add, 0x71, 0x118, 0xd1);
        if (glyph.Count != 1 || glyph[0].Words.Length != 9) throw new InvalidDataException("Glyph 71h is not one POLY_FT4 (80076a10 into +5a0h).");
        for (int i = 0; i < 9; i++) BinaryPrimitives.WriteUInt32LittleEndian(Block.AsSpan(Slot(0x5a0, b) + 4 + 4 * i), glyph[0].Words[i]);
        Block[0x66c] = (byte)b;
    }

    /// <summary>80091064 after its yield (8009157c): +140h's CLUT (both copies) the even one, the list shown (+669h), the
    /// technique list linked (work2 + b7h = 1).</summary>
    public void ShowTechniques()
    {
        Half(0x14e, BattleHudLabels.EvenClut); Half(0x176, BattleHudLabels.EvenClut);
        Block[0x669] = 1; Kind = 1;
    }

    /// <summary>80091d38(slot, cursor, scroll): a learned technique (2 * scroll + cursor) selected: 800916d4 (its name by +140h
    /// at (20h, a4h), 60h x 10h; for character 1 its power, 8009a258, as up to three digits by +190h.. at (8ch + 8 * i, a6h),
    /// +66eh their count), 8009187c (its target and range labels by +320h at (dah, aah) and +370h at (feh, aah)), 80091b38 (its
    /// two description lines by +280h at (30h, b6h) and +2d0h at (30h, c6h)); +66ah the buffer, +66bh set. Not learned: +66bh
    /// cleared.</summary>
    public void SelectTechnique(int cursor, int scroll)
    {
        int index = 2 * (scroll & 0xff) + (cursor & 0xff);
        if (!Learned(index)) { Block[0x66b] = 0; return; }
        int b = _buffer(), column = index & 1;
        Quad(Slot(0x140, b), 0x20, 0xa4, 0x78 * column & 0xf8, 0x10 * (index >> 1) & 0xff, 0x60, 0x10);
        Block[0x66e] = 0;
        if (_techniques.Character == 1)
        {
            int power = Math.Min(100, (_techniques.Records[TechniqueEntry(index) + 0x14] + _techniques.Ether) & 0xff);
            // 8008aaa0: nine decimal digits, the leading zeros ffh up to the first one that is not; 800c3cfa.. the last three.
            Span<int> digits = stackalloc int[9];
            for (int i = 8, n = power; i >= 0; i--, n /= 10) digits[i] = n % 10;
            for (int i = 1; i < 9; i++) { if (digits[i] == 0) { digits[i - 1] = 0xff; continue; } if (digits[i - 1] == 0) digits[i - 1] = 0xff; break; }
            for (int i = 0; i < 3; i++)
            {
                int digit = digits[6 + i]; if (digit == 0xff) continue;
                Line(0x190 + 0x28 * (2 * Block[0x66e] + b), 0x8c + 8 * i, 0xa6, (digit * 8 + 0x78) & 0xf8, 0, 8);
                Block[0x66e]++;
            }
        }
        // 8009187c: the record's descriptor (+0).
        int descriptor = BinaryPrimitives.ReadUInt16LittleEndian(_techniques.Records.AsSpan(TechniqueEntry(index)));
        int target = (descriptor & 0x4000) != 0 ? 9 : (descriptor & 0x1000) != 0 ? 7 : 8;
        int range = (descriptor & 0xf) switch { 1 => 0xd, 2 => 0x15, _ => 0xc };
        foreach (var (prim, entry, x) in new[] { (0x320, target, 0xda), (0x370, range, 0xfe) })
        {
            Line(Slot(prim, b), x, 0xaa, _labels[4 * entry + 2], _labels[4 * entry + 3], _labels[4 * entry]);
            Half(Slot(prim, b) + 0xe, _labels[4 * entry + 1] != 0 ? BattleHudLabels.OddClut : BattleHudLabels.EvenClut);
        }
        // 80091b38: lines (character, or mounted the Gear) * 32 + 2 * index and + 1 of [800d367c], planes 0 and 1.
        int text = ((_techniques.Mounted ? _techniques.Gear : _techniques.Character) * 32 + 2 * index) & 0xffff;
        var strip = new ushort[0x3c * Rows];
        int first = Render(BattleInterfaceSource.Entry(_techniques.Lines, text, _source.Font.Lead), strip, 0x39, 0);
        int second = Render(BattleInterfaceSource.Entry(_techniques.Lines, text | 1, _source.Font.Lead), strip, 0x39, 1);
        _source.Vram.Write(DigitStripX, 0, 0x3c, Rows, strip);
        Line(Slot(0x280, b), 0x30, 0xb6, 0, 0, first);
        Line(Slot(0x2d0, b), 0x30, 0xc6, 0, 0, second);
        Block[0x66a] = (byte)b; Block[0x66b] = 1;
    }

    /// <summary>80091604(y): eight glyphs 66h at (20h, 38h + 8 * i + y) into the pool at work + ba8h; shown.</summary>
    public void TechniqueDots(int y)
    {
        _dots.Clear();
        for (int i = 0; i < 8; i++) _source.Glyphs.Emit(_dots.Add, 0x66, 0x20, (short)(0x38 + 8 * i + y));
        _dotsShown = true;
    }

    /// <summary>80091ec4(v): +0 and +50h on the even CLUT; the row primitives at (34h, 34h) / (b8h, 34h; u 78h) for the names,
    /// (9ch, 34h) / (120h, 34h; u 40h) for the costs, 60h rows high from v; +668h the buffer.</summary>
    public void TechniqueRows(int v)
    {
        int b = _buffer(); v &= 0xff;
        Half(Slot(0, b) + 0xe, BattleHudLabels.EvenClut); Half(Slot(0x50, b) + 0xe, BattleHudLabels.EvenClut);
        Quad(Slot(0, b), 0x34, 0x34, 0, v, 0x60, 0x60);
        Quad(Slot(0x50, b), 0xb8, 0x34, 0x78, v, 0x60, 0x60);
        Quad(Slot(0xa0, b), 0x9c, 0x34, 0, v, 0x10, 0x60);
        Quad(Slot(0xf0, b), 0x120, 0x34, 0x40, v, 0x10, 0x60);
        Block[0x668] = (byte)b;
    }

    // ---- the Special Options (8008cfb8, work2 + b7h = 4) ----

    private BattleHudOptions _options;
    /// <summary>8008cfb8 / 800939cc: option k listed when the pilot's word has its mask (800c3468[k]) and the slot's command
    /// flags (entity +7ah) lack the option's flag (800c324e, 800c3250, 800c3252, 800c323a).</summary>
    public bool OptionListed(int option) => (uint)option < 4 && (_options.Learned & _masks[option]) != 0 && (_options.Disabled & _optionFlags[option]) == 0;
    private readonly int[] _optionFlags = new int[4];

    /// <summary>800930ac(slot, listed, costs) after its 80077610 and 80076ea4 (<see cref="Allocate"/>, <see cref="Labels"/>): the 3ch-word strip at (3c0h, 0) blanked; per option k of four:
    /// a 1bh x 10h blank at (380h, 100h + 10h * k), a listed option's name (system bank 52 at Gear * 4 + k) uploaded 2 rows down,
    /// the digit row blanked at (3c0h, same row), its fuel cost (the Gear's record 25h + k, +24h; 0 unlisted) as four digits at
    /// (3c0h + 2 * i, 2 rows down) with the leading zeros blank (the ones only for a listed option); then +0 (94h, 54h; 60h x 40h)
    /// and +a0h (fch, 54h; 20h x 40h) from (0, 0), +668h the buffer, +669h set, work2 + b7h = 4.</summary>
    public void Options(in BattleHudOptions options)
    {
        _options = options;
        var blank = new ushort[0x3c * Rows];
        _source.Vram.Write(DigitStripX, 0, 0x3c, Rows, blank);
        var strip = new ushort[0x1e * Rows]; var none = blank.AsSpan(0, 6 * Rows);
        for (int k = 0; k < 4; k++)
        {
            bool listed = OptionListed(k); int row = StripY + 0x10 * k;
            int cost = listed ? BinaryPrimitives.ReadUInt16LittleEndian(options.Records.AsSpan(0x28 * (0x25 + k) + 0x24)) : 0;
            Array.Clear(strip);
            _source.Vram.Write(NameStripX, row, 0x1b, 0x10, blank.AsSpan(0, 0x1b * 0x10));
            if (listed)
            {
                Render(System(52, options.Gear * 4 + k), strip, 0x1b, 0);
                _source.Vram.Write(NameStripX, row + 2, 0x1e, Rows, strip);
            }
            _source.Vram.Write(DigitStripX, row, 0x1b, 0x10, blank.AsSpan(0, 0x1b * 0x10));
            bool started = false;
            for (int i = 0, divisor = 1000; i < 3; i++, divisor /= 10)
            {
                int digit = cost / divisor;
                if ((digit & 0xff) != 0 || started)
                {
                    _source.Vram.Write(DigitStripX + 2 * i, row + 2, 6, Rows, _digits[digit & 0xff].AsSpan(0, 6 * Rows));
                    started = true; cost = (ushort)(cost - (digit & 0xff) * divisor);
                }
                else _source.Vram.Write(DigitStripX + 2 * i, row + 2, 6, Rows, none);
            }
            _source.Vram.Write(DigitStripX + 6, row + 2, 6, Rows, listed ? _digits[cost % 10].AsSpan(0, 6 * Rows) : none);
        }
        int b = _buffer();
        Half(Slot(0, b) + 0xe, BattleHudLabels.EvenClut);
        Quad(Slot(0, b), 0x94, 0x54, 0, 0, 0x60, 0x40);
        Quad(Slot(0xa0, b), 0xfc, 0x54, 0, 0, 0x20, 0x40);
        Block[0x668] = (byte)b; Block[0x669] = 1; Kind = 4;
    }

    /// <summary>800939cc(slot, cursor): a listed option selected: 80093578 (its name by +140h at (7ch, a4h), 60h x 10h from row
    /// 10h * cursor; its target and range labels by +320h at (24h, a6h) and +370h at (48h, a6h), from the record's descriptor),
    /// 8009382c (its two description lines, [800c3de8] (Gear * 4 + cursor) * 2 and + 1, by +280h at (88h, b6h) and +2d0h at
    /// (88h, c6h)); +66ah the buffer, +66bh set. Not listed: +66bh cleared.</summary>
    public void SelectOption(int cursor)
    {
        cursor &= 0xff;
        if (!OptionListed(cursor)) { Block[0x66b] = 0; return; }
        int b = _buffer();
        Quad(Slot(0x140, b), 0x7c, 0xa4, 0, cursor << 4 & 0xff, 0x60, 0x10);
        int descriptor = BinaryPrimitives.ReadUInt16LittleEndian(_options.Records.AsSpan(0x28 * (0x25 + cursor)));
        int target = (descriptor & 0x4000) != 0 ? 9 : (descriptor & 0x1000) != 0 ? 7 : 8;
        int range = (descriptor & 0xf) switch { 1 => 0xd, 2 => 0x15, _ => 0xc };
        foreach (var (prim, entry, x) in new[] { (0x320, target, 0x24), (0x370, range, 0x48) })
        {
            Line(Slot(prim, b), x, 0xa6, _labels[4 * entry + 2], _labels[4 * entry + 3], _labels[4 * entry]);
            Half(Slot(prim, b) + 0xe, _labels[4 * entry + 1] != 0 ? BattleHudLabels.OddClut : BattleHudLabels.EvenClut);
        }
        int text = (_options.Gear * 4 + cursor) * 2 & 0xffff;
        var strip = new ushort[0x3c * Rows];
        int first = Render(BattleInterfaceSource.Entry(_options.Lines, text, _source.Font.Lead), strip, 0x39, 0);
        int second = Render(BattleInterfaceSource.Entry(_options.Lines, text | 1, _source.Font.Lead), strip, 0x39, 1);
        _source.Vram.Write(DigitStripX, 0, 0x3c, Rows, strip);
        Line(Slot(0x280, b), 0x88, 0xb6, 0, 0, first);
        Line(Slot(0x2d0, b), 0x88, 0xc6, 0, 0, second);
        Block[0x66a] = (byte)b; Block[0x66b] = 1;
    }

    // ---- the ammunition (80093b08, work2 + b7h = 5) ----

    /// <summary>80093b08(slot) for character 4 while no list is linked (work2 + b7h = 0), from the attack page (8008189c, before
    /// the first input, unless 800d2c34 is 4): its two loaded ammunitions: on foot the character record's +6fh and +72h
    /// (8006d90f / 8006d912 + a4h * character) with the counts at 8006f8ba + id, mounted the Gear record's +0 and +3
    /// (8006dfb0 / 8006dfb3 + a4h * Gear) with the counts at 8006f8ea + id. After its 80077610 and 80076ea4 (<see cref="Allocate"/>, <see cref="Labels"/>): per row r of two: a 1bh x 10h
    /// blank at (380h, 100h + 10h * r), a present ammunition's name (80033848: system bank 23) uploaded 2 rows down; the digit
    /// row blanked at (3c0h, same row); the count's hundreds and tens at (3c0h + 2 * i, 2 rows down) with the leading zeros
    /// blank, its ones at (3c4h, ..) for a present ammunition; then +0's CLUT (copy of the buffer) the even one, +0 at (a0h,
    /// ach; 60h x 20h) and +a0h at (104h, ach; 18h x 20h) from (0, 0), +668h the buffer, +669h set, and window 0 (98h, a8h,
    /// 8ch, 28h) built (8008f8f4 with no growth; it yields).</summary>
    public void Ammunition(int first, int firstCount, int third, int thirdCount, int hudMode)
    {
        var blank = new ushort[0x3c * Rows]; var none = blank.AsSpan(0, 6 * Rows);
        var strip = new ushort[0x1e * Rows];
        Span<int> ids = [first & 0xff, third & 0xff], counts = [firstCount & 0xff, thirdCount & 0xff];
        for (int r = 0; r < 2; r++)
        {
            int row = StripY + 0x10 * r;
            Array.Clear(strip);
            _source.Vram.Write(NameStripX, row, 0x1b, 0x10, blank.AsSpan(0, 0x1b * 0x10));
            if (ids[r] != 0)
            {
                Render(System(23, ids[r]), strip, 0x1b, 0);
                _source.Vram.Write(NameStripX, row + 2, 0x1e, Rows, strip);
            }
            _source.Vram.Write(DigitStripX, row, 0x1b, 0x10, blank.AsSpan(0, 0x1b * 0x10));
            int count = counts[r]; bool started = false;
            for (int i = 0, divisor = 100; i < 2; i++, divisor /= 10)
            {
                int digit = count / divisor & 0xff;
                if (digit != 0 || started) { _source.Vram.Write(DigitStripX + 2 * i, row + 2, 6, Rows, _digits[digit].AsSpan(0, 6 * Rows)); started = true; count = (ushort)(count - digit * divisor); }
                else _source.Vram.Write(DigitStripX + 2 * i, row + 2, 6, Rows, none);
            }
            _source.Vram.Write(DigitStripX + 4, row + 2, 6, Rows, ids[r] != 0 ? _digits[count % 10].AsSpan(0, 6 * Rows) : none);
        }
        int b = _buffer();
        Half(Slot(0, b) + 0xe, BattleHudLabels.EvenClut);
        Quad(Slot(0, b), 0xa0, 0xac, 0, 0, 0x60, 0x20);
        Quad(Slot(0xa0, b), 0x104, 0xac, 0, 0, 0x18, 0x20);
        Block[0x668] = (byte)b; Block[0x669] = 1;
        Window(0, 0x98, 0xa8, 0x8c, 0x28, hudMode);
    }

    /// <summary>80093b08 after its window's yield (800940e8): work2 + b7h = 5 (800745ec links 800743a4: +0, +50h, +a0h, +f0h of
    /// buffer +668h) and work2 + 8eh set.</summary>
    public void ShowAmmunition() { Kind = 5; AmmunitionShown = true; }

    /// <summary>work2 + 8eh: the ammunition window was built (8007fb70 closes it).</summary>
    public bool AmmunitionShown { get; private set; }

    /// <summary>8009413c(slot, close) for character 4: work2 + b7h and window 0's flag cleared; with <paramref name="close"/>
    /// 8007fb70: while work2 + 8eh, window 0 closed (8008fa60) and the block freed after a frame (8007765c).</summary>
    public void HideAmmunition(bool close)
    {
        Kind = 0; _windowShown[0] = false;
        if (close && AmmunitionShown) { Close(0); AmmunitionShown = false; }
    }

    // ---- the links ----

    /// <summary>80073f08: the dots (work2 + 9ch), the cursor (+ 9eh), the bar (+ 9dh), each pool in order (800728b8).</summary>
    public void LinkPieces(MenuOrderTable table, int entry)
    {
        if (_dotsShown) foreach (var packet in _dots) table.Add(entry, packet);
        if (_cursorShown) foreach (var packet in _cursor) table.Add(entry, packet);
        if (_barShown) foreach (var packet in _bar) table.Add(entry, packet);
    }

    /// <summary>800745ec for the Item list (work2 + b7h = 2, 80074870): 800743a4 (+0, +50h, +a0h, +f0h of buffer +668h while +669h),
    /// while +66bh the name and count (+140h, +190h of buffer +66ah), while +66dh 800744bc (+320h, +370h) and 80074554 (+280h,
    /// +2d0h).</summary>
    public void Link(MenuOrderTable table, int entry)
    {
        if (Kind == 0) return;
        if (Kind == 1) { LinkTechniques(table, entry); return; }
        if (Kind == 4) { LinkOptions(table, entry); return; }
        if (Kind == 5) { LinkRows(table, entry); return; }
        if (Kind == 3) { LinkRows(table, entry); return; }
        if (Kind != 2) throw new InvalidOperationException($"List kind {Kind} (work2 + b7h) is not drawn by this port.");
        if (Flag(0x669)) foreach (int prim in (ReadOnlySpan<int>)[0, 0x50, 0xa0, 0xf0]) table.Add(entry, Packet(Slot(prim, Block[0x668])));
        if (!Flag(0x66b)) return;
        int b = Block[0x66a];
        table.Add(entry, Packet(Slot(0x140, b))); table.Add(entry, Packet(Slot(0x190, b)));
        if (!Flag(0x66d)) return;
        foreach (int prim in (ReadOnlySpan<int>)[0x320, 0x370, 0x280, 0x2d0]) table.Add(entry, Packet(Slot(prim, b)));
    }

    /// <summary>800743a4 (the ammunition, 80074a9c): +0, +50h, +a0h, +f0h of buffer +668h while +669h.</summary>
    private void LinkRows(MenuOrderTable table, int entry)
    {
        if (Flag(0x669)) foreach (int prim in (ReadOnlySpan<int>)[0, 0x50, 0xa0, 0xf0]) table.Add(entry, Packet(Slot(prim, Block[0x668])));
    }

    /// <summary>800745ec for the technique list (80074630): 800743a4; while +669h the points (+410h, +460h, +4b0h, +500h, +550h,
    /// +5a0h of buffer +66ch); while +66bh: +3c0h (buffer +66ch) when +66eh, +140h and the +66eh power digits (800728b8 from
    /// +190h) of buffer +66ah, 80074554 (+280h, +2d0h), 800744bc (+320h, +370h).</summary>
    private void LinkTechniques(MenuOrderTable table, int entry)
    {
        if (!Flag(0x669)) return;
        foreach (int prim in (ReadOnlySpan<int>)[0, 0x50, 0xa0, 0xf0]) table.Add(entry, Packet(Slot(prim, Block[0x668])));
        foreach (int prim in (ReadOnlySpan<int>)[0x410, 0x460, 0x4b0, 0x500, 0x550, 0x5a0]) table.Add(entry, Packet(Slot(prim, Block[0x66c])));
        if (!Flag(0x66b)) return;
        if (Flag(0x66e)) table.Add(entry, Packet(Slot(0x3c0, Block[0x66c])));
        int b = Block[0x66a];
        table.Add(entry, Packet(Slot(0x140, b)));
        for (int k = 0; k < Block[0x66e]; k++) table.Add(entry, Packet(0x190 + 0x28 * (b + 2 * k)));
        foreach (int prim in (ReadOnlySpan<int>)[0x280, 0x2d0, 0x320, 0x370]) table.Add(entry, Packet(Slot(prim, b)));
    }

    /// <summary>800745ec for the Special Options (800749e0): 800743a4; while +66bh: +3c0h (buffer +66ch) when +66eh, +140h,
    /// 80074554 (+280h, +2d0h), 800744bc (+320h, +370h) of buffer +66ah.</summary>
    private void LinkOptions(MenuOrderTable table, int entry)
    {
        if (Flag(0x669)) foreach (int prim in (ReadOnlySpan<int>)[0, 0x50, 0xa0, 0xf0]) table.Add(entry, Packet(Slot(prim, Block[0x668])));
        if (!Flag(0x66b)) return;
        if (Flag(0x66e)) table.Add(entry, Packet(Slot(0x3c0, Block[0x66c])));
        int b = Block[0x66a];
        foreach (int prim in (ReadOnlySpan<int>)[0x140, 0x280, 0x2d0, 0x320, 0x370]) table.Add(entry, Packet(Slot(prim, b)));
    }

    /// <summary>80073fb8's window loop for windows 0..3 (each shown window's packets).</summary>
    public void LinkWindows(MenuOrderTable table, int entry)
    {
        for (int window = 0; window < Windows; window++)
            if (_windowShown[window] && _windows[window] is { } packets) foreach (var packet in packets) table.Add(entry, packet);
    }
}
