// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Xeno.Disc;

public enum TextTokenKind : byte
{
    Page, ConfirmPause, Pause, AutoClose, ConfirmWindow, Rate, CharacterDelay,
    /// <summary>0f 09/0a/0c: a number from window register <see cref="TextToken.Value"/> (script variable 16 + 2n when the window opened).</summary>
    Number,
    /// <summary>0f 04: the item name the window's source word 1c names.</summary>
    ItemName,
    /// <summary>0f 05 n: name slot n (80034260: n &lt; 0x80 is slot n of the live name table 8006d634, 20 bytes each; above, table 8006f2e8).</summary>
    CharacterName,
    /// <summary>A 0f control this decoder does not interpret (sub-code and operand kept).</summary>
    Control,
    /// <summary>A byte outside the character set (0, 0xfe, 0xff and controls 4..14 other than the above).</summary>
    UnknownCharacter,
}

/// <summary>A control mark at UTF-16 offset <see cref="Offset"/> of the decoded text.</summary>
public sealed record TextToken(TextTokenKind Kind, int Offset, int Ticks = 0, int Value = 0, int Sub = 0, int ConfirmedTicks = 0, int NumberMode = 0, bool Signed = false);

public sealed record TextMessage(string Text, IReadOnlyList<TextToken> Tokens, int AutoCloseTicks, int? Width, int? Height);

/// <summary>
/// The one text decoder. Message blocks: u32 last index, u16 offset per message, then a (width, height) byte pair per message
/// (window size), then the text. Text bytes: 0 end, 1 line, 2 page, 3 confirm, 0f xx yy control, 16..31 digits, 32..57 capitals,
/// 61..86 small letters, punctuation below, any other 16..253 a font glyph (private-use U+E000 + code).
/// </summary>
public static class XenoText
{
    private static readonly Dictionary<int, char> Punctuation = new()
    {
        [16] = ' ', [17] = '+', [18] = ',', [19] = '-', [20] = '.', [21] = '/', [58] = '[', [59] = ']', [60] = '=', [87] = '!', [88] = '"', [89] = '#', [90] = '%', [91] = '&', [92] = '\'', [93] = '(', [94] = ')', [95] = ':', [96] = '?',
    };

    /// <summary>The character a font code draws (the code itself is the glyph index; this is the text form).</summary>
    public static string Character(int code) =>
        code is >= 22 and <= 31 ? ((char)(code - 22 + '0')).ToString() :
        code is >= 32 and <= 57 ? ((char)(code - 32 + 'A')).ToString() :
        code is >= 61 and <= 86 ? ((char)(code - 61 + 'a')).ToString() :
        Punctuation.TryGetValue(code, out char mark) ? mark.ToString() : ((char)(0xe000 + code)).ToString();

    /// <summary>Text to font codes (the inverse of <see cref="Character"/>), 0-terminated: a name slot's text as the text
    /// renderer reads it (8006d634).</summary>
    public static byte[] Encode(string text, int wideLead = WideLead)
    {
        var bytes = new List<byte>(text.Length + 1);
        foreach (var rune in text.EnumerateRunes())
        {
            int v = rune.Value;
            if (v >= WidePlane)
            {
                int wide = v - WidePlane;
                bytes.Add((byte)(wideLead + (wide >> 8)));
                bytes.Add((byte)(wide & 0xff));
                continue;
            }
            char c = (char)v;
            int code = c is >= '0' and <= '9' ? c - '0' + 22 : c is >= 'A' and <= 'Z' ? c - 'A' + 32 : c is >= 'a' and <= 'z' ? c - 'a' + 61 : c >= 0xe000 && c < 0xe100 ? c - 0xe000 : -1;
            if (code < 0) foreach (var (key, mark) in Punctuation) if (mark == c) code = key;
            if (code < 0) throw new InvalidDataException($"Character '{c}' has no font code.");
            bytes.Add((byte)code);
        }
        bytes.Add(0);
        return bytes.ToArray();
    }

    /// <summary>0f 09/0a/0c (jump table 80018a7c -> 80033cf0): (glyph mode, signed).</summary>
    private static readonly Dictionary<int, (int Mode, bool Signed)> NumberControls = new() { [9] = (0, false), [10] = (1, false), [12] = (1, true) };

    /// <summary>The dialogue font's lead code (font header word 2): codes from here take a second byte.</summary>
    public const int WideLead = 254;
    /// <summary>Two-byte glyphs decode to supplementary private use U+F0000 + page*256 + glyph.</summary>
    public const int WidePlane = 0xf0000;

    public static bool IsEmptyBlock(ReadOnlySpan<byte> block) => block.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(block) == 0xffff;

    public static int Count(ReadOnlySpan<byte> block)
    {
        if (block.Length < 4) throw new InvalidDataException("Message block has no count.");
        if (IsEmptyBlock(block)) return 0;
        uint last = BinaryPrimitives.ReadUInt32LittleEndian(block);
        if (last > 0x7fff || 4 + (last + 1) * 2 > block.Length) throw new InvalidDataException($"Message block count {last + 1} exceeds its {block.Length} bytes.");
        return (int)last + 1;
    }

    /// <summary>8003373c / 80033760: message <paramref name="index"/>'s window size pair (width, height) at block + u16[block]*2
    /// + 6 + index*2. Like retail, the index is not compared with the count; a read outside the block throws.</summary>
    public static (int Width, int Height) WindowCells(ReadOnlySpan<byte> block, int index)
    {
        if (block.Length < 2) throw new InvalidDataException("The dialogue block has no count.");
        int at = BinaryPrimitives.ReadUInt16LittleEndian(block) * 2 + 6 + index * 2;
        if (at < 0 || at + 2 > block.Length) throw new InvalidDataException($"Message {index}'s window size at 0x{at:x} lies outside the {block.Length}-byte dialogue block.");
        return (block[at], block[at + 1]);
    }

    /// <summary>Every message's plain text (names, prompts): glyphs and line breaks, a page break as a blank line; timing controls
    /// add nothing. Controls that print live campaign text (0f 04 item, 0f 05 name, 0f 09/0a/0c number) and bytes that are no
    /// glyph throw: their text comes from the campaign, not the block.</summary>
    public static string[] PlainMessages(ReadOnlySpan<byte> block, int wideLead = WideLead)
    {
        var data = block.ToArray(); var texts = new string[Count(data)];
        for (int index = 0; index < texts.Length; index++) texts[index] = Plain(data, index, wideLead);
        return texts;
    }

    /// <summary>Message <paramref name="index"/> (inside the table) as plain text; see <see cref="PlainMessages"/>.</summary>
    public static string PlainMessage(ReadOnlySpan<byte> block, int index, int wideLead = WideLead) => Plain(block.ToArray(), index, wideLead);

    private static string Plain(byte[] block, int index, int wideLead = WideLead)
    {
        int count = Count(block);
        if ((uint)index >= (uint)count) throw new ArgumentOutOfRangeException(nameof(index), index, $"The block has {count} messages.");
        var message = Decode(block, BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(4 + index * 2)), wideLead: wideLead);
        foreach (var token in message.Tokens)
        {
            if (token.Kind is TextTokenKind.ItemName or TextTokenKind.CharacterName or TextTokenKind.Number) throw new NotSupportedException($"Message {index} has a {token.Kind} control, which prints live campaign text.");
            if (token.Kind == TextTokenKind.UnknownCharacter) throw new InvalidDataException($"Message {index} has character code {token.Value}, which is no glyph.");
        }
        return message.Text;
    }

    public static List<TextMessage> Messages(byte[] block, Func<int, string?>? names = null, int wideLead = WideLead)
    {
        int count = Count(block); var result = new List<TextMessage>(count);
        int first = int.MaxValue;
        for (int index = 0; index < count; index++) first = Math.Min(first, BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(4 + index * 2)));
        for (int index = 0; index < count; index++)
        {
            int metadata = 4 + count * 2 + index * 2;
            bool sized = metadata + 2 <= first;
            result.Add(Decode(block, BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(4 + index * 2)), sized ? block[metadata] : null, sized ? block[metadata + 1] : null, names, wideLead));
        }
        return result;
    }

    /// <summary>
    /// Message <paramref name="index"/> as retail reads it: 80033728 returns block + u16[block+4+index*2] and 8003373c/80033760
    /// read the size pair at block + 4 + count*2 + index*2; neither compares the index with the count, so an index past the
    /// table reads its offset from the size pairs or the text. Defined only while every byte read stays inside the block.
    /// </summary>
    public static TextMessage Message(byte[] block, int index, Func<int, string?>? names = null, int wideLead = WideLead)
    {
        if (IsEmptyBlock(block)) throw new InvalidDataException($"Message {index} reads an empty message block.");
        int count = Count(block);
        int metadata = 4 + count * 2 + index * 2;
        if (index < 0 || 4 + index * 2 + 2 > block.Length || metadata + 2 > block.Length) throw new InvalidDataException($"Message {index} reads its offset outside the message block.");
        int start = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(4 + index * 2));
        if (start >= block.Length || Array.IndexOf(block, (byte)0, start) < 0) throw new InvalidDataException($"Message {index} reads its text outside the message block.");
        var message = Decode(block, start, block[metadata], block[metadata + 1], names, wideLead);
        if (index >= count && message.Tokens is { } tokens && tokens is List<TextToken> list && list.Exists(token => token.Kind is TextTokenKind.Control or TextTokenKind.UnknownCharacter)) throw new InvalidDataException($"Message {index} reads bytes that are not message text.");
        return message;
    }

    /// <summary>Decodes text from <paramref name="cursor"/> to its 0. <paramref name="names"/> resolves 0f 05 name slots into the text
    /// (the slot's current name); without it the name is left to the token.</summary>
    public static TextMessage Decode(byte[] block, int cursor, int? width = null, int? height = null, Func<int, string?>? names = null, int wideLead = WideLead) => Decode(block, cursor, out _, width, height, names, wideLead);

    /// <summary>As <see cref="Decode(byte[], int, int?, int?, Func{int, string?}?, int)"/>; <paramref name="end"/> is the offset
    /// after the message's 0 (the block's length when the text runs to the end without one).</summary>
    public static TextMessage Decode(byte[] block, int cursor, out int end, int? width = null, int? height = null, Func<int, string?>? names = null, int wideLead = WideLead)
    {
        var text = new StringBuilder(); var tokens = new List<TextToken>(); int automatic = 0;
        byte Next() => cursor < block.Length ? block[cursor++] : throw new InvalidDataException($"Message text runs past its block at 0x{cursor:x}.");
        while (cursor < block.Length)
        {
            int value = block[cursor++];
            if (value == 0) break;
            switch (value)
            {
                case 1: text.Append('\n'); break;
                case 2: text.Append("\n\n"); tokens.Add(new(TextTokenKind.Page, text.Length)); break;
                case 3: tokens.Add(new(TextTokenKind.ConfirmPause, text.Length)); break;
                case 15:
                {
                    int sub = Next(), operand = Next();
                    switch (sub)
                    {
                        case 4: cursor--; tokens.Add(new(TextTokenKind.ItemName, text.Length)); break; // 80034188: the operand is source word 1c.
                        case 0: tokens.Add(new(TextTokenKind.Pause, text.Length, Ticks: operand / 2)); break;
                        case 2: automatic += (operand + 2) / 2; tokens.Add(new(TextTokenKind.AutoClose, text.Length, Ticks: (operand + 2) / 2)); break;
                        case 13:
                            // 800343e0: a confirmable delay that must be followed by 0f 02 nn and the end.
                            if (cursor + 3 >= block.Length || block[cursor] != 15 || block[cursor + 1] != 2 || block[cursor + 3] != 0) throw new InvalidDataException($"A confirmable dialogue delay (0f 0d) at 0x{cursor - 3:x} is not followed by its close.");
                            tokens.Add(new(TextTokenKind.ConfirmWindow, text.Length, Ticks: (operand + 2) / 2, ConfirmedTicks: (block[cursor + 2] + 2) / 2 + 1, Value: 255)); break;
                        case 1: tokens.Add(new(TextTokenKind.Rate, text.Length, Value: operand)); break;
                        case 14: tokens.Add(new(TextTokenKind.CharacterDelay, text.Length, Value: operand)); break;
                        case 5:
                            if (names?.Invoke(operand) is { } name) text.Append(name);
                            else tokens.Add(new(TextTokenKind.CharacterName, text.Length, Value: operand));
                            break;
                        default:
                            if (NumberControls.TryGetValue(sub, out var number))
                            {
                                if (operand > 3) throw new InvalidDataException($"Dialogue number register {operand} is outside the window's four registers.");
                                tokens.Add(new(TextTokenKind.Number, text.Length, Value: operand, NumberMode: number.Mode, Signed: number.Signed));
                            }
                            else tokens.Add(new(TextTokenKind.Control, text.Length, Sub: sub, Value: operand));
                            break;
                    }
                    break;
                }
                default:
                    if (value >= 16 && value < wideLead) text.Append(Character(value));
                    else if (value >= wideLead)
                    {
                        // 80034ffc: a lead byte selects a 256-glyph page of the font's wide glyphs; the next byte is the glyph.
                        int second = Next();
                        text.Append(char.ConvertFromUtf32(WidePlane + (value - wideLead) * 256 + second));
                    }
                    else tokens.Add(new(TextTokenKind.UnknownCharacter, text.Length, Value: value));
                    break;
            }
        }
        end = cursor;
        return new(text.ToString(), tokens, automatic, width, height);
    }

    /// <summary>The window cells a message's own glyphs need: (widest line in pixels + 3) / 4 and the most lines on one
    /// page. Text a control prints live (a name, an item, a number) is not counted.</summary>
    public static (int Width, int Height) GlyphCells(TextMessage message, XenoFont font)
    {
        int widest = 0, tallest = 0, from = 0;
        void Page(int to, bool broken)
        {
            // A page break wrote "\n\n" before its token.
            string page = message.Text[from..(broken ? to - 2 : to)]; var lines = page.Split('\n');
            tallest = Math.Max(tallest, lines.Length);
            foreach (string line in lines)
            {
                int pixels = 0;
                foreach (var rune in line.EnumerateRunes()) pixels += rune.Value >= WidePlane ? 12 : font.Advance(Encode(rune.ToString())[0]);
                widest = Math.Max(widest, pixels);
            }
            from = to;
        }
        foreach (var token in message.Tokens) if (token.Kind == TextTokenKind.Page) Page(token.Offset, true);
        Page(message.Text.Length, false);
        return ((widest + 3) / 4, tallest);
    }

    /// <summary>
    /// A message block with a pack's messages in place. For each entry of <paramref name="replacements"/> whose number is
    /// a message of the block and whose source digest is that message's own bytes (offset through its 0), the entry's
    /// bytes are appended to the block and the message's offset points at them; nothing else in the block moves, so every
    /// read retail makes of the other messages is unchanged. The message's window size pair grows or shrinks by the
    /// difference in <see cref="GlyphCells"/> between the two texts, keeping the room the original left for live text.
    /// An entry that is not message text ending in 0 throws; an entry for other data is ignored (the original stands).
    /// </summary>
    public static byte[] Replace(byte[] block, Wol.Engine.Install.ContentReplacements replacements, XenoFont font)
    {
        if (IsEmptyBlock(block)) return block;
        int count = Count(block), first = int.MaxValue;
        for (int index = 0; index < count; index++) first = Math.Min(first, BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(4 + index * 2)));
        byte[]? header = null; var added = new List<byte>();
        foreach (int index in replacements.Indices.Order())
        {
            if (index >= count) continue;
            int start = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(4 + index * 2));
            if (start >= block.Length) continue;
            TextMessage original; int end;
            try { original = Decode(block, start, out end, wideLead: font.Lead); }
            catch (InvalidDataException) { continue; }
            if (end > block.Length || block[end - 1] != 0 || replacements.For(index, block.AsSpan(start, end - start)) is not { } data) continue;
            var replacement = Decode(data, 0, out int length, wideLead: font.Lead);
            if (length != data.Length || data[^1] != 0) throw new InvalidDataException($"Replacement message {index} is not message text ending in 0.");
            foreach (var token in replacement.Tokens) if (token.Kind == TextTokenKind.UnknownCharacter && !original.Tokens.Any(known => known.Kind == TextTokenKind.UnknownCharacter && known.Value == token.Value)) throw new InvalidDataException($"Replacement message {index} has byte {token.Value}, which is no glyph and is not in the original.");
            int at = block.Length + added.Count;
            if (at > ushort.MaxValue) throw new InvalidDataException($"Replacement message {index} would start at 0x{at:x}, past the block's 16-bit offsets.");
            header ??= (byte[])block.Clone();
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4 + index * 2), (ushort)at);
            int metadata = 4 + count * 2 + index * 2;
            if (metadata + 2 <= first)
            {
                var (oldWidth, oldHeight) = GlyphCells(original, font); var (newWidth, newHeight) = GlyphCells(replacement, font);
                header[metadata] = (byte)Math.Clamp(block[metadata] + newWidth - oldWidth, 1, 255);
                header[metadata + 1] = (byte)Math.Clamp(block[metadata + 1] + newHeight - oldHeight, 1, 255);
            }
            added.AddRange(data);
        }
        return header == null ? block : [.. header, .. added];
    }
}

/// <summary>
/// A decoded message in the shape the runtime's dialogue consumers read (<c>DialogueMessage.Load</c>,
/// <c>DialogueNumberTemplate.Load</c>): text, tokens (type, offset, ticks/value), auto_close_ticks and dimensions.
/// </summary>
public static class XenoTextJson
{
    /// <summary>80033cf0 glyph indices per number mode (mode*16+digit through the two-byte table, system member 27, 80033abc):
    /// mode 0 the symbol glyphs 61..6a with 7e (minus) and 7d (plus); mode 1 the digits 16..1f with 13 and 11.</summary>
    private static (string Digits, string Minus, string Plus) NumberGlyphs(int mode) => mode == 0
        ? (string.Concat(System.Linq.Enumerable.Range(0x61, 10).Select(XenoText.Character)), XenoText.Character(0x7e), XenoText.Character(0x7d))
        : (string.Concat(System.Linq.Enumerable.Range(0x16, 10).Select(XenoText.Character)), XenoText.Character(0x13), XenoText.Character(0x11));

    public static void Write(System.Text.Json.Utf8JsonWriter writer, TextMessage message)
    {
        writer.WriteStartObject(); writer.WriteString("text", message.Text); writer.WriteStartArray("tokens");
        foreach (var token in message.Tokens)
        {
            writer.WriteStartObject();
            switch (token.Kind)
            {
                case TextTokenKind.Page: writer.WriteString("type", "page"); break;
                case TextTokenKind.ConfirmPause: writer.WriteString("type", "confirm_pause"); break;
                case TextTokenKind.ItemName: writer.WriteString("type", "item_name"); break;
                case TextTokenKind.Pause: writer.WriteString("type", "pause"); writer.WriteNumber("ticks", token.Ticks); break;
                case TextTokenKind.AutoClose: writer.WriteString("type", "auto_close"); writer.WriteNumber("ticks", token.Ticks); break;
                case TextTokenKind.ConfirmWindow: writer.WriteString("type", "confirm_window"); writer.WriteNumber("ticks", token.Ticks); writer.WriteNumber("confirmed_ticks", token.ConfirmedTicks); writer.WriteNumber("timeout_choice", token.Value); break;
                case TextTokenKind.Rate: writer.WriteString("type", "rate"); writer.WriteNumber("value", token.Value); break;
                case TextTokenKind.CharacterDelay: writer.WriteString("type", "character_delay"); writer.WriteNumber("value", token.Value); break;
                case TextTokenKind.Number:
                {
                    var (digits, minus, plus) = NumberGlyphs(token.NumberMode);
                    writer.WriteString("type", "number"); writer.WriteNumber("register", token.Value); writer.WriteString("digits", digits);
                    if (token.Signed) { writer.WriteString("minus", minus); writer.WriteString("plus", plus); }
                    break;
                }
                case TextTokenKind.CharacterName: writer.WriteString("type", "character_name"); writer.WriteNumber("value", token.Value); break;
                case TextTokenKind.Control: writer.WriteString("type", "unresolved"); writer.WriteNumber("sub", token.Sub); writer.WriteNumber("value", token.Value); break;
                case TextTokenKind.UnknownCharacter: writer.WriteString("type", "unresolved_character"); writer.WriteNumber("value", token.Value); break;
            }
            writer.WriteNumber("offset", token.Offset);
            writer.WriteEndObject();
        }
        writer.WriteEndArray(); writer.WriteNumber("auto_close_ticks", message.AutoCloseTicks);
        writer.WriteStartObject("dimensions");
        if (message.Width != null) { writer.WriteNumber("width", message.Width.Value); writer.WriteNumber("height", message.Height!.Value); }
        writer.WriteEndObject(); writer.WriteEndObject();
    }

    public static string Serialize(IEnumerable<TextMessage> messages)
    {
        using var stream = new System.IO.MemoryStream();
        using (var writer = new System.Text.Json.Utf8JsonWriter(stream)) { writer.WriteStartArray(); foreach (var message in messages) Write(writer, message); writer.WriteEndArray(); }
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}

/// <summary>The 16x11 dialogue font (directory 1 file 4, packed): u16 highest code, glyph offset, lead, wide offset, narrow count,
/// trail, base code; 22 bytes per glyph (11 rows of u16, bit 7-column for columns 0..7 and 23-column for 8..15).</summary>
public sealed class XenoFont
{
    public byte[] Data { get; }
    public int Highest { get; }
    public int GlyphOffset { get; }
    public int Lead { get; }
    public int WideOffset { get; }
    public int Narrow { get; }
    public int Trail { get; }
    public int Base { get; }

    public static XenoFont Load(XenoDisc disc) => new(XenoDisc.Unpack(disc.DirectoryFile(1, 4)));

    public XenoFont(byte[] data)
    {
        Data = data;
        if (data.Length < 14) throw new InvalidDataException("Truncated dialogue font header.");
        ushort At(int index) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(index * 2));
        Highest = At(0); GlyphOffset = At(1); Lead = At(2); WideOffset = At(3); Narrow = At(4); Trail = At(5); Base = At(6);
        if (GlyphOffset != 14 || Base != 16 || data.Length < GlyphOffset + (Highest - Base + 1) * 22) throw new InvalidDataException("Unrecognized dialogue font.");
    }

    /// <summary>Pixel advance: 8 for the first <see cref="Narrow"/> glyphs, 12 for the rest.</summary>
    public int Advance(int code) => code - Base < Narrow ? 8 : 12;

    /// <summary>The 16x11 ink mask of a one-byte code.</summary>
    public bool[,] Glyph(int code)
    {
        if (code < Base || code > Highest) throw new ArgumentOutOfRangeException(nameof(code), $"Font code {code} is outside {Base}..{Highest}.");
        var result = new bool[11, 16]; int at = GlyphOffset + (code - Base) * 22;
        for (int row = 0; row < 11; row++)
        {
            int bits = BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan(at + row * 2));
            for (int column = 0; column < 16; column++) result[row, column] = (bits & 1 << (column < 8 ? 7 - column : 23 - column)) != 0;
        }
        return result;
    }

    /// <summary>The bitmap-font definition the engine's <c>BitmapFontAsset.Load</c> reads for <see cref="Atlas"/>: per character its
    /// 16x11 cell and advance (size 11, ascent 11, descent 1).</summary>
    public string DefinitionJson(string texture = "graphics/dialogue.font")
    {
        using var stream = new MemoryStream();
        using (var writer = new System.Text.Json.Utf8JsonWriter(stream))
        {
            writer.WriteStartObject(); writer.WriteNumber("schema", 1); writer.WriteNumber("size", 11); writer.WriteNumber("ascent", 11); writer.WriteNumber("descent", 1);
            writer.WriteStartObject("glyphs");
            for (int code = Base; code <= Highest; code++)
            {
                int index = code - Base;
                int codePoint = code < Lead ? char.ConvertToUtf32(XenoText.Character(code), 0) : XenoText.WidePlane + (code - Lead);
                writer.WriteStartObject(codePoint.ToString());
                writer.WriteStartArray("rect"); writer.WriteNumberValue(index % 16 * 16); writer.WriteNumberValue(index / 16 * 12); writer.WriteNumberValue(16); writer.WriteNumberValue(11); writer.WriteEndArray();
                writer.WriteNumber("advance", Advance(code)); writer.WriteEndObject();
            }
            writer.WriteEndObject(); writer.WriteString("texture", texture); writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>All one-byte glyphs as a 256-wide white-on-transparent atlas, 16 per row in 16x12 cells (the installer's layout).</summary>
    public RgbaImage Atlas()
    {
        var atlas = new RgbaImage(256, ((Highest - Base) / 16 + 1) * 12);
        for (int code = Base; code <= Highest; code++)
        {
            int index = code - Base, x0 = index % 16 * 16, y0 = index / 16 * 12; var glyph = Glyph(code);
            for (int row = 0; row < 11; row++) for (int column = 0; column < 16; column++)
                    if (glyph[row, column]) { int at = ((y0 + row) * 256 + x0 + column) * 4; atlas.Pixels[at] = atlas.Pixels[at + 1] = atlas.Pixels[at + 2] = atlas.Pixels[at + 3] = 255; }
        }
        return atlas;
    }
}

/// <summary>The kernel's 31 twenty-byte name slots (directory 16 file 1): 0..10 characters, 11..30 Gears. Menu glyphs one per
/// halfword: 10..19 digits, 1a hyphen, 20..39 capitals, 3d..56 small letters; 0f or 0 ends.</summary>
public static class XenoNames
{
    public const int Slots = 31, SlotBytes = 20;

    public static string[] Load(XenoDisc disc) => Decode(disc.DirectoryFile(16, 1));

    public static string[] Decode(byte[] kernel)
    {
        if (kernel.Length < Slots * SlotBytes) throw new InvalidDataException("Truncated name slots.");
        var names = new string[Slots];
        for (int slot = 0; slot < Slots; slot++) names[slot] = Name(kernel.AsSpan(slot * SlotBytes, SlotBytes));
        return names;
    }

    public static string Name(ReadOnlySpan<byte> raw)
    {
        var text = new StringBuilder();
        for (int at = 0; at + 1 < raw.Length; at += 2)
        {
            int value = raw[at];
            if (value is 0x0f or 0) break;
            if (raw[at + 1] != 0) throw new InvalidDataException($"Two-byte name glyph {raw[at + 1]:x2}{value:x2} is not decoded.");
            text.Append(value switch
            {
                >= 0x10 and <= 0x19 => (char)(value - 0x10 + '0'),
                0x1a => '-',
                >= 0x20 and <= 0x39 => (char)(value - 0x20 + 'A'),
                0x3a => '[',
                0x3b => ']',
                0x3c => '=',
                >= 0x3d and <= 0x56 => (char)(value - 0x3d + 'a'),
                0xc3 => ' ',
                _ => (char)(0xe000 + value),
            });
        }
        return text.ToString();
    }
}
