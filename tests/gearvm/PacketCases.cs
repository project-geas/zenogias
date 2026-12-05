// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xeno.Battle;
using Xeno.Battling;
using Xeno.Field;

namespace Xeno.Tests.GearVm;

/// <summary>`packets ORACLE.json [ORACLE.json...]` (retail/retail_gear_packets.py): every packet build (8002c8cc) and Gear
/// draw call (8002c700 from 8009f844) of a retail battle run against <see cref="GearPackets"/> from the same inputs (the
/// model, the object's flags and work buffer, the GTE's registers, the kernel's texture state and bounds): each byte the
/// port knows equals retail's, each byte it leaves (never written, an ordering-table link) is one retail did not write
/// (the a5h fill) or a link; and per Gear (8009f844) the light and drawing matrices of every record
/// (<see cref="BattleGears.RecordMatrices"/>) equal the GTE's at its 8002c700.</summary>
internal static class PacketCases
{
    internal static byte[] Hex(JsonElement e, string name) => Convert.FromHexString(e.GetProperty(name).GetString()!);
    private static uint HexWord(string s) => Convert.ToUInt32(s, 16);

    private static GteRegisters Gte(JsonElement e)
    {
        var g = new GteRegisters { RgbcKnown = true };
        var d = e.GetProperty("gte").GetProperty("data").EnumerateArray().Select(x => HexWord(x.GetString()!)).ToArray();
        var c = e.GetProperty("gte").GetProperty("control").EnumerateArray().Select(x => HexWord(x.GetString()!)).ToArray();
        Array.Copy(d, g.Data, 32); Array.Copy(c, g.Control, 32);
        for (int i = 0; i < 3; i++) g.ColourCodeKnown[i] = true;
        return g;
    }

    private static GearPacketKernel Kernel(JsonElement e)
    {
        var k = Gte(e); var x = e.GetProperty("kernel");
        var kernel = new GearPacketKernel { XBound = x.GetProperty("x_bound").GetUInt32(), YBound = x.GetProperty("y_bound").GetUInt32(), OrderShift = (int)x.GetProperty("shift").GetUInt32(), Cull = x.GetProperty("cull").GetUInt32() };
        kernel.Page = (ushort)x.GetProperty("page").GetUInt32(); kernel.Clut = (ushort)x.GetProperty("clut").GetUInt32();
        kernel.PageBase = x.GetProperty("page_base").GetUInt32(); kernel.ClutBase = x.GetProperty("clut_base").GetUInt32();
        kernel.PageMode = x.GetProperty("page_mode").GetUInt32(); kernel.ClutAsIs = x.GetProperty("clut_as_is").GetUInt32();
        Array.Copy(k.Data, kernel.Gte.Data, 32); Array.Copy(k.Control, kernel.Gte.Control, 32); kernel.Gte.RgbcKnown = true;
        for (int i = 0; i < 3; i++) kernel.Gte.ColourCodeKnown[i] = true;
        return kernel;
    }

    /// <summary>The model block as the port addresses it: the object headers' pointers (+08..+14) made offsets.</summary>
    private static byte[] Model(JsonElement e)
    {
        var bytes = Hex(e, "bytes"); uint b = HexWord(e.GetProperty("base").GetString()!);
        int count = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        for (int i = 0; i < count; i++)
            for (int f = 8; f <= 0x14; f += 4)
            {
                int at = 0x10 + i * 0x38 + f; uint p = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at));
                if (p != 0) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), p - b);
            }
        return bytes;
    }

    private static GearPacketMemory Memory(string name, byte[] bytes, byte state)
    {
        var m = new GearPacketMemory(name, bytes.Length); bytes.CopyTo(m.Bytes, 0); m.State.AsSpan().Fill(state); return m;
    }

    /// <summary>Compares the port's bytes with retail's after: known bytes equal; unknown ones retail left as before, or a link.</summary>
    private static (int Known, int Left, int Links, List<string> Bad) Compare(GearPacketMemory port, byte[] before, byte[] after)
    {
        int known = 0, left = 0, links = 0; var bad = new List<string>();
        for (int i = 0; i < after.Length; i++)
        {
            byte state = port.State[i];
            if (state == GearPacketMemory.Known) { known++; if (port.Bytes[i] != after[i]) bad.Add($"+{i:x} port {port.Bytes[i]:x2} retail {after[i]:x2}"); }
            else if (state == GearPacketMemory.OrderLink) links++;
            else { left++; if (after[i] != before[i]) bad.Add($"+{i:x} port leaves it ({port.Why(i)}), retail wrote {after[i]:x2} over {before[i]:x2}"); }
        }
        return (known, left, links, bad);
    }

    public static int Run(string[] paths)
    {
        int builds = 0, draws = 0, gears = 0, matrices = 0, failed = 0, changed = 0, culled = 0; long bytes = 0, links = 0, left = 0, written = 0;
        foreach (string path in paths)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var models = new Dictionary<int, byte[]>();
            JsonElement? gear = null; GearSkeleton? skeleton = null; var expected = new Dictionary<int, (BattlingMatrix L, BattlingMatrix M)>(); bool lightsKnown = true;
            foreach (var e in document.RootElement.GetProperty("events").EnumerateArray())
            {
                string op = e.GetProperty("op").GetString()!;
                if (op == "model") { models[e.GetProperty("id").GetInt32()] = Model(e); continue; }
                if (op == "gear")
                {
                    gears++; gear = e;
                    var skel = Hex(e, "skel"); var ctrl = Hex(e, "ctrl");
                    skeleton = new GearSkeleton(skel.Length / GearSkeleton.RecordSize); skel.CopyTo(skeleton.Records, 0);
                    static BattlingMatrix M(byte[] b) { short S(int o) => BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(o)); int W(int o) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(o));
                        return new() { M00 = S(0), M01 = S(2), M02 = S(4), M10 = S(6), M11 = S(8), M12 = S(10), M20 = S(12), M21 = S(14), M22 = S(16), Tx = W(20), Ty = W(24), Tz = W(28) }; }
                    var view = M(Hex(e, "view")); var light = M(Hex(e, "light"));
                    var points = Hex(e, "points");
                    // 8009f8f4: rows 1 / 2 are the point lights' (BattleGears.LightRow; 0 when a width 800d330a + 14h n is 0).
                    lightsKnown = true;
                    int scale = BinaryPrimitives.ReadUInt16LittleEndian(ctrl.AsSpan(0x1c)), lift = BinaryPrimitives.ReadInt16LittleEndian(ctrl.AsSpan(0x24));
                    GearRibbon Point(int n)
                    {
                        short P(int o) => BinaryPrimitives.ReadInt16LittleEndian(points.AsSpan(0x14 * n + o));
                        var r = new GearRibbon { Width = (ushort)P(6) }; for (int i = 0; i < 3; i++) r.Position[i] = P(2 * i); return r;
                    }
                    (light.M10, light.M11, light.M12) = BattleGears.LightRow(Point(0), scale, lift, skeleton);
                    (light.M20, light.M21, light.M22) = BattleGears.LightRow(Point(1), scale, lift, skeleton);
                    expected.Clear();
                    BattleGears.RecordMatrices(view, light, skeleton, BinaryPrimitives.ReadUInt16LittleEndian(ctrl.AsSpan(0x1c)), (r, block, l, m) => expected[r] = (l, m));
                    continue;
                }
                if (op != "build" && op != "draw") continue;
                var model = models[e.GetProperty("model").GetInt32()];
                var obj = new GearPackets.ModelObject(model, e.GetProperty("object").GetInt32());
                var kernel = Kernel(e);
                var before = Hex(e, "before"); var after = Hex(e, "after");
                string name = $"{Path.GetFileName(path)} {op} frame {e.GetProperty("frame").GetInt32()} object {obj.Index}";
                var bad = new List<string>();
                if (op == "build")
                {
                    builds++;
                    var state = new GearPackets.ObjectState { Flags = (ushort)e.GetProperty("flags").GetInt32() };
                    var workBefore = Hex(e, "work_before");
                    if (workBefore.Length > 0) state.Work = Memory("work", workBefore, GearPacketMemory.Known);
                    var packets = Memory("packets", before, GearPacketMemory.NeverWritten);
                    GearPacketMemory? taken = null;
                    GearPackets.Build(kernel, obj, state, packets, e.GetProperty("mode").GetInt32(), () => taken = Memory("work", Enumerable.Repeat((byte)0xa5, (int)obj.WorkSize).ToArray(), GearPacketMemory.NeverWritten), name);
                    var r = Compare(packets, before, after); bytes += r.Known; left += r.Left; bad.AddRange(r.Bad);
                    var workAfter = Hex(e, "work_after");
                    if (state.Work != null && workAfter.Length > 0)
                    {
                        var w = Compare(state.Work, workBefore.Length > 0 ? workBefore : Enumerable.Repeat((byte)0xa5, workAfter.Length).ToArray(), workAfter);
                        bad.AddRange(w.Bad.Select(x => "work " + x));
                    }
                    if (state.Flags != e.GetProperty("flags_after").GetInt32()) bad.Add($"flags port {state.Flags:x} retail {e.GetProperty("flags_after").GetInt32():x}");
                    var ka = e.GetProperty("kernel_after");
                    if (kernel.Page != ka.GetProperty("page").GetUInt32() || kernel.Clut != ka.GetProperty("clut").GetUInt32()) bad.Add($"texture state port {kernel.Page:x}/{kernel.Clut:x} retail {ka.GetProperty("page").GetUInt32():x}/{ka.GetProperty("clut").GetUInt32():x}");
                }
                else
                {
                    draws++;
                    var state = new GearPackets.ObjectState { Flags = obj.Flags0 };
                    var work = Hex(e, "work"); if (work.Length > 0) state.Work = Memory("work", work, GearPacketMemory.Known);
                    var packets = Memory("packets", before, GearPacketMemory.Known);
                    if (!GearPackets.DrawObject(kernel, obj, state, packets, 0, name)) culled++;
                    if (e.GetProperty("drawn").GetInt32() == 0 != (kernel.Cull != 0 && GearPackets.Culled(Kernel(e), obj))) bad.Add("8003101c's answer differs");
                    var r = Compare(packets, before, after); bytes += r.Known; links += r.Links; bad.AddRange(r.Bad);
                    int w = 0; for (int i = 0; i < after.Length; i++) if (after[i] != before[i]) w++;
                    if (w > 0) { changed++; written += w; }
                    // The Gear draw's matrices for this record (8009f844).
                    int record = e.GetProperty("record").GetInt32();
                    if (gear != null && expected.TryGetValue(record, out var x))
                    {
                        matrices++;
                        var c = e.GetProperty("gte").GetProperty("control").EnumerateArray().Select(v => HexWord(v.GetString()!)).ToArray();
                        static uint[] Words(in BattlingMatrix m) { static uint P(short a, short b) => (ushort)a | (uint)(ushort)b << 16; return [P(m.M00, m.M01), P(m.M02, m.M10), P(m.M11, m.M12), P(m.M20, m.M21), (ushort)m.M22]; }
                        var rt = Words(x.M); var llm = Words(x.L);
                        for (int i = 0; i < 5; i++)
                        {
                            uint mask = i == 4 ? 0xffffu : 0xffffffffu;
                            if ((c[i] & mask) != rt[i]) bad.Add($"record {record} RT word {i} port {rt[i]:x8} retail {c[i] & mask:x8}");
                            if (lightsKnown && (c[8 + i] & mask) != llm[i]) bad.Add($"record {record} LLM word {i} port {llm[i]:x8} retail {c[8 + i] & mask:x8}");
                        }
                        if (c[5] != (uint)x.M.Tx || c[6] != (uint)x.M.Ty || c[7] != (uint)x.M.Tz) bad.Add($"record {record} TR port {x.M.Tx},{x.M.Ty},{x.M.Tz} retail {(int)c[5]},{(int)c[6]},{(int)c[7]}");
                    }
                    else if (gear != null) bad.Add($"record {record}: the port's 8009f844 does not draw it");
                }
                if (bad.Count > 0)
                {
                    failed++;
                    if (failed <= 12) Console.WriteLine($"GEARVM_PACKETS_DIFF {name}: {bad.Count} bytes, first {string.Join("; ", bad.Take(6))}");
                }
            }
        }
        Console.WriteLine($"GEARVM_PACKETS builds={builds} draws={draws} gears={gears} matrices={matrices} failed={failed} known_bytes={bytes} links={links} unwritten={left} draws_writing={changed} bytes_written={written} culled={culled}");
        return failed == 0 && builds + draws > 0 ? 0 : 1;
    }
}
