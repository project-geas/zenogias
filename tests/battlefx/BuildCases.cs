// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xeno.Disc;

namespace Xeno.Tests.BattleFx;

/// <summary>`buildcases FILE`: each retail case (retail/retail_frame_build_cases.py: the kernel frame build 8001dae8 in the
/// MIPS sandbox) run through <see cref="SpriteBank.BuildParts"/>: the parts buffer, +36 / +38, the part count (+40 bits
/// 2..7), and the VRAM writes (place, size, words) in the order the queue applies them must match.</summary>
internal static class BuildCases
{
    private sealed class Host() : Xeno.Battle.BattleEffectHostBase(() => 0)
    {
        public readonly List<(int, int, int, int, int, int)> Moves = new();
        public override void MoveImage(int x, int y, int width, int height, int toX, int toY) => Moves.Add((x, y, width, height, toX, toY));
        public override int ActionResult(Xeno.Battle.BattleEffectTask task) => throw new InvalidOperationException("no action in a build case");
    }

    public static int Run(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var banks = document.RootElement.GetProperty("banks").EnumerateObject().ToDictionary(p => p.Name, p => new SpriteBank(Convert.FromHexString(p.Value.GetString()!)));
        int total = 0, failed = 0, uploads = 0, parts = 0, captures = 0, shifts = 0, rotated = 0;
        foreach (var item in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            total++;
            var bank = banks[item.GetProperty("set").GetString()!];
            var buffer = Convert.FromHexString(item.GetProperty("parts").GetString()!);
            (int, int) Pair(string name) { var a = item.GetProperty(name); return (a[0].GetInt32(), a[1].GetInt32()); }
            Dictionary<int, (int X, int Y)>? pages = null;
            if (item.GetProperty("pages").ValueKind == JsonValueKind.Array) { pages = new(); int k = 0; foreach (var p in item.GetProperty("pages").EnumerateArray()) pages[k++] = (p[0].GetInt32(), p[1].GetInt32()); }
            var queue = new List<SpriteUpload>();
            var origin = Pair("origin");
            // A packed frame of drawing type 0eh is placed by 8001f530 (the interpreter's rotating slots) instead.
            bool rotating = item.GetProperty("rotating").GetBoolean(); var slots = new Xeno.RotatingPictureSlots { Row = item.GetProperty("slot")[0].GetInt32(), Column = item.GetProperty("slot")[1].GetInt32() };
            int frameNumber = item.GetProperty("frame").GetInt32();
            if (rotating && frameNumber <= (bank.U16(bank.FrameTable) & 0x1ff)) origin = slots.Take(bank.U8(bank.FrameTable + bank.U16(bank.FrameTable + frameNumber * 2) + 4));
            string? problem = null; int height, extent;
            int count;
            try { count = bank.BuildParts(item.GetProperty("frame").GetInt32(), buffer, new SpritePlace(origin, Pair("clut")), item.GetProperty("semi").GetInt32(), item.GetProperty("colour").GetUInt32(), item.GetProperty("scale").GetInt32(),
                item.GetProperty("palettes").GetBoolean(), item.GetProperty("variant").GetInt32(), pages, queue, out height, out extent); }
            catch (InvalidDataException error) { failed++; Console.WriteLine($"case {total - 1} ({item.GetProperty("set").GetString()} frame {item.GetProperty("frame").GetInt32()}): {error.Message}"); continue; }
            var expected = Convert.FromHexString(item.GetProperty("parts_after").GetString()!);
            uint w40 = item.GetProperty("w40").GetUInt32(), before = item.GetProperty("w40_before").GetUInt32();
            if (count < 0) { if (!expected.SequenceEqual(buffer)) problem = "a frame past the set changed parts"; else if ((w40 & 0xfc) != (before & 0xfc)) problem = "retail built a frame past the set"; }
            else
            {
                if ((int)((w40 >> 2) & 0x3f) != (count & 0x3f)) problem = $"count {count} retail {(w40 >> 2) & 0x3f}";
                else if (height != item.GetProperty("h36").GetInt32() || extent != item.GetProperty("e38").GetInt32()) problem = $"+36/+38 {height}/{extent} retail {item.GetProperty("h36").GetInt32()}/{item.GetProperty("e38").GetInt32()}";
                for (int at = 0; at < expected.Length && problem == null; at++)
                    if (expected[at] != buffer[at]) problem = $"part {at / SpriteBank.PartSize} byte +{at % SpriteBank.PartSize:x2}: {buffer[at]:x2} retail {expected[at]:x2}";
                parts += count;
            }
            var retail = item.GetProperty("queue").EnumerateArray().Reverse().ToList();
            if (problem == null && retail.Count != queue.Count) problem = $"{queue.Count} VRAM writes, retail {retail.Count}";
            for (int k = 0; problem == null && k < retail.Count; k++)
            {
                var r = retail[k]; var q = queue[k];
                if ((q.X, q.Y, q.Width, q.Height) != (r[1].GetInt32(), r[2].GetInt32(), r[3].GetInt32(), r[4].GetInt32())) problem = $"write {k}: ({q.X},{q.Y},{q.Width},{q.Height}) retail ({r[1]},{r[2]},{r[3]},{r[4]})";
                else if (r[0].GetInt32() < 0 != (q.Words == null)) problem = $"write {k}: clear/load differs";
                else if (q.Words != null)
                    for (int i = 0; i < q.Words.Length && problem == null; i++)
                        if (q.Words[i] != bank.U16(r[0].GetInt32() + i * 2)) problem = $"write {k} word {i} differs";
                uploads++;
            }
            // f9 3d (800b4edc) and f9 27 (800b6464) on the parts the build left, as instructions of the interpreter.
            if (problem == null)
            {
                var host = new Host(); var vm = new Xeno.Battle.BattleEffectVm(host);
                var shift = item.GetProperty("shift");
                var task = new Xeno.Battle.BattleEffectTask { Name = "case", Code = [0xf9, 0x3d, 0, 0, 0xf9, 0x27, (byte)shift[0].GetInt32(), (byte)shift[1].GetInt32(), 0, 0], Cursor = 0, PartsBuilt = true };
                buffer.CopyTo(task.Parts, 0); task.Set32(0x40, w40); task.Set8(0x8c, 0x10); vm.Add(task);
                vm.Execute(task); vm.Execute(task);
                var moves = item.GetProperty("moves").EnumerateArray().Select(m => (m[0].GetInt32(), m[1].GetInt32(), m[2].GetInt32(), m[3].GetInt32(), m[4].GetInt32(), m[5].GetInt32())).ToList();
                if (!moves.SequenceEqual(host.Moves)) problem = $"f9 3d moves {string.Join(" ", host.Moves)} retail {string.Join(" ", moves)}";
                var shifted = Convert.FromHexString(item.GetProperty("parts_shifted").GetString()!);
                for (int at = 0; at < shifted.Length && problem == null; at++)
                    if (shifted[at] != task.Parts[at]) problem = $"f9 27: part {at / SpriteBank.PartSize} byte +{at % SpriteBank.PartSize:x2}: {task.Parts[at]:x2} retail {shifted[at]:x2}";
                if (problem == null) { captures++; shifts += task.PartCount; }
            }
            if (problem == null && (slots.Row, slots.Column) != (item.GetProperty("slot_after")[0].GetInt32(), item.GetProperty("slot_after")[1].GetInt32())) problem = $"8001f530 slots ({slots.Row},{slots.Column}) retail {item.GetProperty("slot_after")}";
            if (problem == null && rotating) rotated++;
            if (problem != null) { failed++; if (failed <= 12) Console.WriteLine($"case {total - 1} ({item.GetProperty("set").GetString()} frame {item.GetProperty("frame").GetInt32()}): {problem}"); }
        }
        Console.WriteLine($"BATTLEFX_BUILD cases={total} failed={failed} parts={parts} vram_writes={uploads} f93d_captures={captures} f927_parts={shifts} rotating_slots={rotated}");
        return failed == 0 ? 0 : 1;
    }
}
