// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xeno.Field;

namespace Xeno.Tests.FieldVm;

/// <summary>Runs retail_text_cases.py's frames (80034888 / 800345e0 in the sandbox) through FieldTextWindow.</summary>
internal static class TextCases
{
    internal sealed class Source(JsonElement font, byte[]? system = null, byte[][]? names = null, int[]? party = null) : IFieldTextSource
    {
        public readonly byte[] System = system ?? [];
        public readonly byte[][] Names = names ?? [];
        public int FontLead => font.GetProperty("lead").GetInt32();
        public int FontNarrow => font.GetProperty("narrow").GetInt32();
        public int FontTrail => font.GetProperty("trail").GetInt32();
        public int FontBase => font.GetProperty("base").GetInt32();
        public TextCursor SystemMember(int member) => system == null ? throw new NotSupportedException() : new(System, XenoBinary.S32(System, 4 + 4 * member));
        public TextCursor Name(int slot) => names == null ? throw new NotSupportedException() : new(Names[slot], 0);
        public int PartyName(int code) => party == null ? throw new NotSupportedException() : party[code - 0x80];
        public int ItemName(int code) => throw new NotSupportedException();
        public ReadOnlySpan<byte> Glyph(int lead, int code) => throw new NotSupportedException();
    }

    public static int Run(string path)
    {
        using var document = JsonDocument.Parse(System.IO.File.ReadAllBytes(path));
        var root = document.RootElement; var system = Convert.FromHexString(root.GetProperty("system").GetString()!);
        long systemBase = root.GetProperty("system_base").GetInt64(), messageBase = root.GetProperty("message_base").GetInt64(), namesBase = root.GetProperty("names_base").GetInt64(), digits = root.GetProperty("digits").GetInt64();
        int cases = 0, frames = 0, failed = 0;
        foreach (var item in root.GetProperty("cases").EnumerateArray())
        {
            cases++;
            var message = Convert.FromHexString(item.GetProperty("message").GetString()!);
            var names = item.GetProperty("names").EnumerateArray().Select(n => Convert.FromHexString(n.GetString()!)).ToArray();
            var source = new Source(root.GetProperty("font"), system, names, item.GetProperty("party").EnumerateArray().Select(p => p.GetInt32()).ToArray());
            long Address(TextCursor cursor)
            {
                if (cursor.Data == message) return messageBase + cursor.At;
                if (cursor.Data == system) return systemBase + cursor.At;
                int slot = Array.IndexOf(names, cursor.Data);
                return slot >= 0 ? namesBase + 20 * slot + cursor.At : digits + cursor.At;
            }
            var s = item.GetProperty("state"); int S(string name) => s.GetProperty(name).GetInt32();
            var text = new FieldTextWindow();
            text.Initialise(S("row"), S("x"), S("y"), S("width"), S("lines"));
            text.Width = (short)S("width"); text.Column = (short)S("column"); text.Line = (short)S("line"); text.Flags = (ushort)S("flags"); text.Top = (short)S("top"); text.Written = (short)S("written");
            text.Cursor = text.Return = new TextCursor(message, 0);
            text.Speed = (byte)S("speed"); text.FrameSpeed = (byte)S("frame_speed"); text.SavedSpeed = (byte)S("saved"); text.Stop = (byte)S("stop"); text.EndPending = (byte)S("end"); text.Mark = (byte)S("mark"); text.Highlight = (byte)S("highlight");
            for (int k = 0; k < 4; k++) text.Numbers[k] = S("n" + k);
            text.Selector = (short)S("selector"); text.Timer = (short)S("timer"); text.Delay = (short)S("delay"); text.DelayReload = (short)S("reload");
            if (S("queued") == 1) text.Enqueue(new TextCursor(message, 0));
            var confirms = item.GetProperty("confirms").EnumerateArray().Select(c => c.GetBoolean()).ToArray();
            int frame = 0; string? error = null;
            foreach (var after in item.GetProperty("frames").EnumerateArray())
            {
                frames++;
                try { if (confirms[frame]) text.Confirm(); text.Frame(source); }
                catch (Exception exception) { error = $"frame {frame}: runtime threw {exception.Message}"; break; }
                var actual = new Dictionary<string, long>
                {
                    ["column"] = text.Column, ["line"] = text.Line, ["x"] = text.X, ["y"] = text.Y, ["width"] = text.Width, ["lines"] = text.Lines, ["row"] = text.Row, ["flags"] = text.Flags,
                    ["top"] = text.Top, ["written"] = text.Written, ["cursor"] = Address(text.Cursor), ["ret"] = Address(text.Return), ["speed"] = text.Speed, ["frame_speed"] = text.FrameSpeed,
                    ["saved"] = text.SavedSpeed, ["stop"] = text.Stop, ["end"] = text.EndPending, ["mark"] = text.Mark, ["highlight"] = text.Highlight, ["n0"] = text.Numbers[0], ["n1"] = text.Numbers[1],
                    ["n2"] = text.Numbers[2], ["n3"] = text.Numbers[3], ["selector"] = text.Selector, ["queued"] = text.Queue.Count, ["timer"] = text.Timer, ["delay"] = text.Delay, ["reload"] = text.DelayReload,
                };
                foreach (var (name, value) in actual)
                    if (after.GetProperty(name).GetInt64() != value) { error = $"frame {frame}: {name} retail {after.GetProperty(name).GetInt64():x}, runtime {value:x}"; break; }
                if (error == null)
                {
                    var columns = after.GetProperty("columns").EnumerateArray().Select(c => c.GetInt32()).ToArray();
                    if (!columns.SequenceEqual(text.LineColumns.Select(c => (int)c))) error = $"frame {frame}: line columns retail [{string.Join(",", columns)}], runtime [{string.Join(",", text.LineColumns)}]";
                }
                if (error != null) break;
                frame++;
            }
            if (error != null) { if (failed++ < 10) Console.WriteLine($"case {cases - 1} ({item.GetProperty("message").GetString()![..Math.Min(40, item.GetProperty("message").GetString()!.Length)]}): {error}"); }
        }
        Console.WriteLine($"retail text cases: {cases - failed} match, {failed} differ ({frames} frames)");
        return failed == 0 ? 0 : 1;
    }
}
