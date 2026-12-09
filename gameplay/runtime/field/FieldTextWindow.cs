// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Xeno.Field;

/// <summary>A position in a text buffer: the bytes retail's text pointer (+0x1c / +0x20) walks.</summary>
public readonly record struct TextCursor(byte[] Data, int At)
{
    public byte this[int offset] => At + offset < Data.Length ? Data[At + offset] : throw new InvalidOperationException($"Text read at 0x{At + offset:x} runs past its {Data.Length}-byte buffer.");
    public TextCursor Advance(int count) => this with { At = At + count };
    /// <summary>80033728(block, index): block + u16[block + 4 + 2*index].</summary>
    public TextCursor Message(int index) => this with { At = At + (this[4 + 2 * index] | this[5 + 2 * index] << 8) };
}

/// <summary>
/// What the text renderer reads outside its window record: the font's code ranges (8005934c lead, 80059354 narrow
/// count, 80059358 trail, 80059364 base; font header words 2, 4, 5, 6, set by 80033558), the system text table
/// [80059360] (member pointers, 800335f4), the name slots 8006d634 (20 bytes each), the party-name map 8006f2e8 and the
/// button map 80050238.
/// </summary>
public interface IFieldTextSource
{
    int FontLead { get; }
    int FontNarrow { get; }
    int FontTrail { get; }
    int FontBase { get; }
    /// <summary>[80059360] + 4*member: the member's start in the system text.</summary>
    TextCursor SystemMember(int member);
    /// <summary>8006d634 + 20*slot: the name slot's text.</summary>
    TextCursor Name(int slot);
    /// <summary>8006f2e8[code] for codes 0x80..0xff (0f 05): the name slot, 0xff none.</summary>
    int PartyName(int code);
    /// <summary>80050238[code] (0f 0f): the pad button configuration entry, an index into system member 49 (button names).</summary>
    int ItemName(int code);
    /// <summary>80034ffc's glyph bitmap (22 bytes) for a character: one byte (lead 0) or lead and code.</summary>
    ReadOnlySpan<byte> Glyph(int lead, int code);
}

/// <summary>
/// The text part of a dialogue window record (800c26b0 + 0x498*i, offsets +0x00..+0x90): the main executable's text
/// renderer state. <see cref="Frame"/> is 80034888 (queue start, page clear, timers, the character step 80033df0) without
/// its drawing; the lines keep the glyphs drawn so the presenter shows exactly them. One owner: the window model.
/// </summary>
public sealed class FieldTextWindow
{
    /// <summary>+0x00 column (4-pixel units), +0x02 line being written, +0x04/+0x06 text origin, +0x0a width (units, odd),
    /// +0x0c lines, +0x0e glyph-buffer row base, +0x16 top line, +0x18 lines written.</summary>
    public short Column, Line, X, Y, Width, Lines, Row, Top, Written;
    /// <summary>+0x10: 2 frameless, 4 message running, 8 stopped (+0x6b), 0x10, 0x20 clear page, 0x40 page pending,
    /// 0x80 in a nested string, 0x100 fast (three times the speed), 0x200 a timed close a confirm cancels.</summary>
    public ushort Flags;
    /// <summary>+0x1c the text pointer, +0x20 where a nested string returns.</summary>
    public TextCursor Cursor, Return;
    /// <summary>+0x68 characters per frame, +0x69 this frame's, +0x6a the saved rate; +0x6b why it stopped (1 end, 2 page,
    /// 3 key); +0x6c end once the timer runs out; +0x6d (0f 0b); +0x6e the highlighted line (0xff none).</summary>
    public byte Speed = 1, FrameSpeed = 1, SavedSpeed, Stop, EndPending, Mark, Highlight = 0xff;
    /// <summary>Optional constant characters-per-frame override read from patched boot executables (80034964: ori $v0, $zero, N).</summary>
    public byte? SpeedOverride;
    /// <summary>Not retail: a confirm while the page types writes the rest of the page at once (<see cref="FillPage"/>).</summary>
    public bool Filling;

    /// <summary>80034964 in the boot executable: retail holds <c>lbu $v0, 0x68($s0)</c> (92020068); fast/instant text patches
    /// replace it with <c>ori $v0, $zero, N</c> (340200NN).</summary>
    public static byte? ReadSpeedOverride(byte[] executable)
    {
        if (executable.Length < 0x800 || Xeno.Disc.XenoExecutable.IsJapanese(executable)) return null;
        uint load = BinaryPrimitives.ReadUInt32LittleEndian(executable.AsSpan(0x18));
        long at = 0x800L + 0x80034964u - load;
        if (at < 0 || at + 4 > executable.Length) return null;
        uint word = BinaryPrimitives.ReadUInt32LittleEndian(executable.AsSpan((int)at));
        return (word & 0xffff0000u) == 0x34020000u ? (byte)(word & 0xffu) : null;
    }
    /// <summary>+0x70..+0x7c: the number registers (variables 0x16/0x18/0x1a/0x1c at 8007f9c8).</summary>
    public readonly int[] Numbers = new int[4];
    /// <summary>+0x80: the item selector 0f 04 reads (the low half of variable 0x1c).</summary>
    public short Selector;
    /// <summary>+0x84 timer, +0x86 character delay left, +0x88 character delay.</summary>
    public short Timer, Delay, DelayReload;
    /// <summary>+0x8c / +0x82: queued messages (80034714 appends).</summary>
    public readonly Queue<TextCursor> Queue = new();
    /// <summary>The glyphs (lead, code) drawn on each line (the line primitives +0x58 hold <see cref="LineColumns"/>).</summary>
    public List<(byte Lead, byte Code)>[] LineGlyphs = [];
    public short[] LineColumns = [];
    /// <summary>The colour 80034800 gave every line's glyph sprites (a9: 0xef 0x1e 0xf0); null while untouched.</summary>
    public (byte R, byte G, byte B)? LineColour;

    /// <summary>
    /// The line records' VRAM part (80032f54, line stride 0x60): +0x5c the strip's V, +0x5e its CLUT (800595d4 for an even
    /// strip line, 80059414 for an odd one), +0x5a the plane (0: bits 0-1, 1: bits 2-3), +0x52 the upload rectangle's y.
    /// </summary>
    public struct LineSlot { public byte V; public ushort Clut; public byte Plane; public short RectY; }
    public LineSlot[] Slots = [];
    /// <summary>80032f54's VRAM origin (a1, the strip's x in words; +0x0e holds its y) and the text CLUTs 80033698 left
    /// (800595d4 even, 80059414 odd).</summary>
    public int VramX;
    public ushort ClutEven, ClutOdd;
    /// <summary>+0x12: words per raster row ((width | 1) + 3); +0x2c the raster (+0x12 * 14 words) 80034ffc draws into and
    /// LoadImage (80044894) uploads one 13-row strip of after each character step. Only kept when <see cref="Rasterized"/>.</summary>
    public int RowWords;
    public ushort[] Raster = [];
    public bool Rasterized;

    /// <summary>80032f54(record, ..., row, x, y, width, lines): the text fields it sets.</summary>
    public void Initialise(int row, int x, int y, int width, int lines) => Initialise(row, x, y, width, lines, 0, 0, 0, false);

    /// <summary>80032f54(record, vramX, vramY, x, y, width, lines) with the VRAM strip (+0x0e = vramY) and the text CLUTs;
    /// line t takes the strip rows vramY + 13*(t/2) and plane t &amp; 1.</summary>
    public void Initialise(int row, int x, int y, int width, int lines, int vramX, ushort clutEven, ushort clutOdd, bool rasterized)
    {
        VramX = vramX; ClutEven = clutEven; ClutOdd = clutOdd; Rasterized = rasterized;
        RowWords = (width | 1) + 3; Raster = rasterized ? new ushort[RowWords * 14] : [];
        Slots = new LineSlot[Math.Max(0, lines)];
        for (int t = 0; t < Slots.Length; t++) Slots[t] = Slot(row, t);
        X = (short)x; Flags = 0; Timer = 0; Queue.Clear(); Speed = FrameSpeed = 1; Width = (short)(width | 1);
        EndPending = SavedSpeed = Mark = Stop = 0; Highlight = 0xff; Row = (short)row; Y = (short)y; Lines = (short)lines;
        LineGlyphs = new List<(byte, byte)>[Math.Max(0, lines)]; for (int i = 0; i < LineGlyphs.Length; i++) LineGlyphs[i] = new();
        LineColumns = new short[Math.Max(0, lines)]; LineColour = null;
    }

    /// <summary>The VRAM part of a line record that writes strip line <paramref name="k"/> (80032f54 / 80033ec8).</summary>
    private LineSlot Slot(int row, int k) => new() { V = (byte)(row + 13 * (k / 2)), Clut = (k & 1) != 0 ? ClutOdd : ClutEven, Plane = (byte)(k & 1), RectY = (short)(row + 13 * (k / 2)) };

    private int _fontLead = Xeno.Disc.XenoText.WideLead;
    /// <summary>The lines as drawn (80034888 draws line +0x16 first): one text line each, glyphs through the one text decoder's
    /// character map, wide glyphs (lead byte) in the plane <see cref="Xeno.Disc.XenoText.WidePlane"/>.</summary>
    public string Shown()
    {
        var text = new System.Text.StringBuilder();
        for (int row = 0; row < Lines; row++)
        {
            if (row != 0) text.Append('\n');
            foreach (var (lead, code) in LineGlyphs[(Top + row) % Lines])
                text.Append(lead == 0 ? Xeno.Disc.XenoText.Character(code) : char.ConvertFromUtf32(Xeno.Disc.XenoText.WidePlane + (lead - _fontLead) * 256 + code));
        }
        return text.ToString();
    }

    /// <summary>80033cd0: the stop reason (+0x6b) while stopped (+0x10 bit 8), else 0.</summary>
    public int Stopped => (Flags & 8) != 0 ? Stop : 0;

    /// <summary>80034714: queue a message (+0x82 + 1).</summary>
    public void Enqueue(TextCursor message) => Queue.Enqueue(message);

    /// <summary>800345e0: a confirm: the stop clears; a timed close (0x200) is cancelled.</summary>
    public void Confirm()
    {
        Flags &= 0xfff7;
        if ((Flags & 0x200) != 0) { Timer = 0; EndPending = 0; Flags &= 0xfdff; }
    }

    /// <summary>Not retail (the player's "confirm fills the text" option): while the message types and has not stopped,
    /// the rest of the page is written in this frame; pauses inside the page (0f 00, the per-character delay) are skipped.
    /// The page's own stops (end, key wait, page break) and a timed close still stop it.</summary>
    public void FillPage()
    {
        if ((Flags & 4) != 0 && (Flags & 0x48) == 0) Filling = true;
    }

    /// <summary>80034614: with no timer running the message ends (+0x6c = 0, +0x10 keeps only bit 2).</summary>
    public void EndIfIdle()
    {
        if (Timer == 0) { EndPending = 0; Flags &= 2; }
    }

    /// <summary>800346a4 (+ 8003463c): end now and drop the queue.</summary>
    public void Abort()
    {
        EndPending = 0; Timer = 0; Flags &= 2;
        if (Timer == 0) Queue.Clear();
    }

    /// <summary>80034874 / 8003487c: highlight one line / none.</summary>
    public void SetHighlight(int line) => Highlight = (byte)line;

    /// <summary>80034800: every line's glyph sprites take one colour.</summary>
    public void Colour(byte r, byte g, byte b) { if (Lines > 0) LineColour = (r, g, b); }

    /// <summary>80034888 without drawing.</summary>
    public void Frame(IFieldTextSource source) => Frame(source, null, 0);

    /// <summary>80034888: the frame's text; with a sink the line sprites, the two draw modes and the strip upload as
    /// retail links and loads them (<see cref="FieldWindowPackets"/>), drawn from buffer <paramref name="buffer"/>.</summary>
    public void Frame(IFieldTextSource source, IFieldWindowSink? sink, int buffer)
    {
        if ((Flags & 4) == 0)
        {
            if (Queue.Count == 0) return;
            Cursor = Queue.Dequeue();
            Flags = (ushort)((Flags & 2) | 0x24);
            if (SavedSpeed != 0) { Speed = SavedSpeed; SavedSpeed = 0; }
            DelayReload = 0; Delay = 0; FrameSpeed = Speed; Filling = false;
        }
        int baseSpeed = SpeedOverride ?? Speed;
        FrameSpeed = (byte)((Flags & 0x100) != 0 ? Math.Min(255, baseSpeed * 3) : baseSpeed);
        if ((Flags & 0x40) != 0 && (Flags & 8) == 0) Flags = (ushort)((Flags & 0xffbf) | 0x20);
        if ((Flags & 0x20) != 0)
        {
            Top = Written = Line = Column = 0;
            for (int line = 0; line < Lines; line++) { LineColumns[line] = 0; LineGlyphs[line].Clear(); }
            // 800349c0..800349f0: only the first line record's strip is reset (V and rectangle at +0x0e, the even CLUT, plane 0).
            if (Slots.Length > 0) Slots[0] = new() { V = (byte)Row, Clut = ClutEven, Plane = 0, RectY = Row };
            Flags &= 0xffde;
        }
        if (sink != null) FieldWindowPackets.TextLines(this, sink);
        if (Timer != 0) Timer--;
        else if (Delay != 0) Delay--;
        else
        {
            Delay = DelayReload;
            for (int steps = 0; (Flags & 0x58) == 0 && steps < (Filling ? 256 : 1); steps++)
            {
                int line = Line;
                Step(source);
                // 80034d58..80034d74: LoadImage(line[+2] + 0x50, raster): the strip of the line now written. The raster holds
                // two lines' planes, so a line is uploaded only by its own step: a strip loaded again after the next line's
                // first glyphs went into the raster would carry them into the line two above.
                if (sink != null && Rasterized && Line < Slots.Length) sink.Upload(VramX, Slots[Line].RectY, RowWords, 13, Raster);
                if (!Filling || (Flags & 4) == 0 || EndPending != 0) break;
                // A window that scrolls (+0x10 bit 0) moves its lines up with each new one: the fill stops there.
                if ((Flags & 1) != 0 && line != Line) { Filling = false; break; }
                if (Timer != 0) { if ((Flags & 0x200) != 0) break; Timer = 0; }
                Delay = 0;
            }
            if ((Flags & 0x48) != 0 || (Flags & 4) == 0) Filling = false;
        }
        if (Timer != 0 && --Timer == -1) Flags &= 0xffef;
        Flags &= 0xfeff;
        // 80034db8..80034e64: a window without the frameless flag (+0x10 bit 2) links its box, the TILE 80032f54 made at
        // +0x48 (black, semi-transparent; 80033050, 80043bfc) at (x - 7, y - 5), ((width | 1) * 4 + 0xd) x (lines * +0x14 + 0xa).
        if (sink != null && (Flags & 2) == 0) sink.Link(FieldWindowPackets.Tile(0, true, X - 7, Y - 5, ((Width | 1) << 2) + 0xd, Lines * 14 + 0xa));
        if (sink != null) sink.Link(FieldWindowPackets.TextMode(VramX, Row));   // 80034e78: AddPrim(+0x30)
    }

    /// <summary>
    /// 80034eac(text, raster, width, plane): one line of text rendered at once into a caller's strip through the kernel's
    /// scratch window 80059fd8 (one line, <paramref name="width"/> | 1 columns, rows of (width | 1) + 3 words, column and
    /// line 0, no flags, timer 0, frame speed 0x64) and one character step 80033df0, the glyphs stamped into
    /// <paramref name="plane"/> &amp; 1 of <paramref name="raster"/> (13 rows of that many words). Returns the line's columns
    /// times 4 (its width in pixels).
    /// </summary>
    public static int RenderLine(IFieldTextSource source, TextCursor text, int width, int plane, ushort[] raster)
    {
        var line = new FieldTextWindow();
        line.Initialise(0, 0, 0, width, 1, 0, 0, 0, true);
        if (raster.Length < line.RowWords * 13) throw new ArgumentException($"80034eac's strip needs {line.RowWords * 13} words.", nameof(raster));
        line.Raster = raster; line.Slots[0].Plane = (byte)(plane & 1);
        line.Cursor = text; line.Speed = 1; line.FrameSpeed = 0x64;
        line.Step(source);
        return line.LineColumns[0] * 4;
    }

    /// <summary>80033df0: the characters of one frame.</summary>
    private void Step(IFieldTextSource source)
    {
        int count = FrameSpeed;
        if (Width < Column)
        {
            Column = 0; Line++; Written++;
            if (Line >= Lines) { Line = 0; Flags |= 1; }
            if ((Flags & 1) != 0)
            {
                LineColumns[Top] = 0; LineGlyphs[Top].Clear();
                if (++Top >= Lines) Top = 0;
            }
            // 80033ec8..80033fa8: the new line writes strip line Written mod (Lines + 1).
            if (Line < Slots.Length) Slots[Line] = Slot(Row, Written % (Lines + 1));
        }
        if (EndPending != 0) { EndPending = 0; Flags &= 0xfffb; return; }
        count--;
        while (count != -1)
        {
            int value = Cursor[0];
            switch (value)
            {
                case 0:
                    if ((Flags & 0x80) != 0) { Flags &= 0xff7f; Cursor = Return.Advance(1); count--; continue; }
                    Flags |= 8; Stop = 1; EndPending = 1; return;
                case 3: Stop = 3; Flags |= 8; Cursor = Cursor.Advance(1); return;
                case 2:
                    Stop = 2; Flags |= 0x48; Cursor = Cursor.Advance(Cursor[1] == 1 ? 2 : 1); return;
                case 1: Column = 0x64; Cursor = Cursor.Advance(1); return;
                case 0xf:
                    if (Control(source, ref count)) return;
                    continue;
            }
            int lead = 0, code = value, length = 1;
            _fontLead = source.FontLead;
            if (value >= source.FontLead) { lead = value; code = Cursor[1]; length = 2; }
            int width = lead == 0 ? (code - source.FontBase < source.FontNarrow ? 2 : 3) : lead == source.FontLead ? (code < source.FontTrail ? 2 : 3) : 3;
            if (Width < Column + width) { Column = (short)(Column + width); return; }
            LineGlyphs[Line].Add(((byte)lead, (byte)code));
            if (Rasterized) Xeno.Disc.LabelRaster.Stamp(Raster, RowWords, Column, Slots[Line].Plane, source.Glyph(lead, code));   // 80034568
            Cursor = Cursor.Advance(length); Column = (short)(Column + width); LineColumns[Line] = Column;
            count--;
        }
    }

    /// <summary>0f nn (jump table 80018a7c). Returns true when the frame's step ends.</summary>
    private bool Control(IFieldTextSource source, ref int count)
    {
        int sub = Cursor[1];
        if (sub >= 0x10) { count--; return false; }
        switch (sub)
        {
            case 0: Timer = Cursor[2]; Cursor = Cursor.Advance(3); return true;
            case 1:
            {
                int rate = Cursor[2];
                if (rate != 0) { count += rate; SavedSpeed = Speed; Speed = FrameSpeed = (byte)rate; }
                else { int saved = SavedSpeed; SavedSpeed = 0; Speed = FrameSpeed = (byte)saved; }
                Cursor = Cursor.Advance(3); count--; return false;
            }
            case 2: EndPending = 1; Timer = Cursor[2]; Cursor = Cursor.Advance(3); return true;
            case 3:
            {
                int member = Cursor[2], index = Cursor[3]; Cursor = Cursor.Advance(3);
                Push(source.SystemMember(member).Message(index)); return false;
            }
            case 4:
            {
                Cursor = Cursor.Advance(1);
                int member = (Selector & 0xff00) switch { 0 => 22, 0x100 => 23, 0x200 => 17, 0x300 => 51, 0x400 => 50, _ => -1 };
                count--;
                if (member < 0) return false;
                Push(source.SystemMember(member).Message(Selector & 0xff)); return false;
            }
            case 5:
            {
                int code = Cursor[2]; Cursor = Cursor.Advance(2);
                if (code < 0x80) Push(source.Name(code));
                else
                {
                    int slot = source.PartyName(code);
                    Push(slot == 0xff ? source.SystemMember(26).Message(0) : source.Name(slot));
                }
                return false;
            }
            case 6: case 7: case 8:
            {
                int index = Cursor[2]; Cursor = Cursor.Advance(2);
                Push(source.SystemMember(23 + sub - 6).Message(index)); return false;
            }
            case 9: case 10: case 12:
            {
                int register = Cursor[2]; Cursor = Cursor.Advance(2);
                Push(Number(source, register < 4 ? Numbers[register] : throw new InvalidOperationException($"0f {sub:x2}: number register {register} is outside the window's four (+0x70)."), sub == 9 ? 0 : 1, sub == 12));
                return false;
            }
            case 11: Mark = Cursor[2]; Cursor = Cursor.Advance(2); count--; return false;
            case 13: { int ticks = Cursor[2]; Cursor = Cursor.Advance(3); EndPending = 1; Flags |= 0x200; Timer = (short)ticks; return true; }
            case 14:
            {
                int previous = Speed; Speed = FrameSpeed = 1; SavedSpeed = (byte)previous;
                DelayReload = Delay = Cursor[2]; Cursor = Cursor.Advance(3); return true;
            }
            default: // 15
            {
                int code = Cursor[2]; Cursor = Cursor.Advance(2);
                Push(source.SystemMember(49).Message(source.ItemName(code))); return false;
            }
        }
    }

    /// <summary>80033dd4: a nested string; its end returns past the control (+0x20 + 1).</summary>
    private void Push(TextCursor text) { Return = Cursor; Cursor = text; Flags |= 0x80; }

    /// <summary>80033cf0(value, mode, signed) + 80033abc: ten digits (mode*16 + digit) with leading zeros dropped, a sign
    /// (mode*16 + 0xb, or 0xa when negative) when signed, each through system member 27's two-byte table.</summary>
    public static TextCursor Number(IFieldTextSource source, int value, int mode, bool signed)
    {
        int bias = mode << 4, sign = 0; uint rest = (uint)value;
        if (signed) { sign = 0xb; if (value < 0) { rest = (uint)-value; sign = 0xa; } }
        var digits = new List<int>(11); uint power = 1000000000;
        for (int k = 0; k < 10; k++) { digits.Add((int)(rest / power) + bias); rest %= power; power /= 10; }
        int first = 0; while (first < 9 && digits[first] == bias) first++;
        var codes = digits.GetRange(first, 10 - first);
        if (sign != 0) codes.Insert(0, sign + bias);
        var table = source.SystemMember(27); var text = new List<byte>();
        foreach (int code in codes)
        {
            int high = table[code * 2], low = table[code * 2 + 1];
            if (high != 0) text.Add((byte)high);
            text.Add((byte)low);
        }
        text.Add(0);
        return new TextCursor(text.ToArray(), 0);
    }
}

/// <summary>The text renderer's outside reads from the disc: the dialogue font (<see cref="Xeno.Disc.XenoFont"/>), the system
/// text (directory 1 file 5, unpacked: u32 count, u32 member offsets; 8003342c makes them pointers, [80059360] = the
/// table) and the campaign's name slots and party.</summary>
public sealed class FieldTextSource(Xeno.Disc.XenoFont font, byte[] system, Func<int, byte[]> name, Func<int, int> partyName, byte[] buttonMap, byte[]? fallbackGlyph = null) : IFieldTextSource
{
    public ReadOnlySpan<byte> Glyph(int lead, int code) => Xeno.Disc.LabelRaster.Glyph(font, lead, code, fallbackGlyph);
    public int FontLead => font.Lead;
    public int FontNarrow => font.Narrow;
    public int FontTrail => font.Trail;
    public int FontBase => font.Base;
    public TextCursor SystemMember(int member)
    {
        int count = XenoBinary.S32(system, 0);
        if ((uint)member >= (uint)count) throw new InvalidOperationException($"System text member {member} is outside its {count} members.");
        return new TextCursor(system, XenoBinary.S32(system, 4 + 4 * member));
    }
    public TextCursor Name(int slot) => new(name(slot), 0);
    public int PartyName(int code) => partyName(code - 0x80);
    /// <summary>80050238[code] (0f 0f): the pad button configuration the pad init leaves (800362c8..80036308: bytes 0..7 =
    /// 0..7, then byte 0 = 1; the rest as the executable holds them), through system member 49 (button names).</summary>
    public int ItemName(int code) => (uint)code < (uint)buttonMap.Length ? buttonMap[code] : throw new InvalidOperationException($"0f 0f {code:x2} reads past the button map 80050238.");

    /// <summary>The button map as the pad init leaves it, from the boot executable's bytes at 80050238.</summary>
    public static byte[] ButtonMap(byte[] executable)
    {
        var map = executable.AsSpan(Xeno.Disc.XenoExecutable.FileOffset(executable, 0x80050238u), 0x100).ToArray();
        for (int index = 0; index < 8; index++) map[index] = (byte)index;
        map[0] = 1;
        return map;
    }
}
