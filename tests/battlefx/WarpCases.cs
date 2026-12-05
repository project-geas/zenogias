// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xeno.Battle;

namespace Xeno.Tests.BattleFx;

/// <summary>`warpcases FILE`: the retail run of module 6's warp (retail/retail_screen_warp_cases.py: setup 801fc470, then
/// a4h frames of the tick 801fc000 and the draw 801fc11c) replayed on BattleScreenWarp with the module's mode byte: for the
/// sampled frames the block's words (+38..+54, +5c..+60), the draw's matrix and corner vectors per triangle in order, the
/// POLY_GT3 colours (three equal channels), u/v and texture page (15-bit, x 2c0h + 16 * column, y 100h) must match, and
/// the projection's offset and screen distance (a0h, 70h; 200h).</summary>
internal static class WarpCases
{
    public static int Run(string path, string disc)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        var warp = new BattleScreenWarp(root.GetProperty("mode").GetInt32() != 0);
        int failed = 0, triangles = 0, frames = 0; var sampled = root.GetProperty("frames").EnumerateArray().ToDictionary(f => f.GetProperty("frame").GetInt32());
        var geometry = root.GetProperty("geometry").EnumerateArray().Select(g => string.Join(",", g.EnumerateArray().Select(x => x.ToString()))).ToArray();
        if (!geometry.SequenceEqual(new[] { "offset,160,112", "screen,512" })) { failed++; Console.WriteLine("geometry: " + string.Join(" ", geometry)); }
        for (int frame = 0; frame < BattleScreenWarp.Frames; frame++)
        {
            warp.Tick();
            var (matrix, drawn) = warp.Draw();
            if (!sampled.TryGetValue(frame, out var item)) continue;
            frames++;
            int[] words = [warp.Brightness, warp.Phase, warp.Amplitude, warp.Count, warp.Speed, warp.TX, warp.TY, warp.TZ, warp.AngleX, warp.AngleY, warp.AngleZ];
            var retailWords = item.GetProperty("words").EnumerateArray().Select(e => e.GetInt32()).ToArray();
            // +38 brightness, +3c phase, +40 amplitude, +44 frames, +48 speed, +4c..+54 translation, +5c..+60 angles.
            if (!words.SequenceEqual(retailWords)) { failed++; Console.WriteLine($"frame {frame}: words {string.Join(",", words)} retail {string.Join(",", retailWords)}"); continue; }
            var calls = item.GetProperty("calls").EnumerateArray().ToArray(); var prims = item.GetProperty("triangles").EnumerateArray().ToArray();
            int[] m = [matrix.M11, matrix.M12, matrix.M13, matrix.M21, matrix.M22, matrix.M23, matrix.M31, matrix.M32, matrix.M33, matrix.TX, matrix.TY, matrix.TZ];
            string? problem = calls.Length != drawn.Count ? $"retail projected {calls.Length} triangles, C# {drawn.Count}" : null;
            for (int n = 0; problem == null && n < drawn.Count; n++)
            {
                var t = drawn[n]; var call = calls[n]; var prim = prims[n];
                int[] retailMatrix = [.. call.GetProperty("rotation").EnumerateArray().Select(e => (int)(short)e.GetInt32()), .. call.GetProperty("translation").EnumerateArray().Select(e => e.GetInt32())];
                if (!m.SequenceEqual(retailMatrix)) problem = $"triangle {n} matrix [{string.Join(",", m)}] retail [{string.Join(",", retailMatrix)}]";
                var vectors = string.Join(" ", t.Vectors.Select(v => $"{v.X},{v.Y},{v.Z}"));
                var retailVectors = string.Join(" ", call.GetProperty("vectors").EnumerateArray().Select(v => string.Join(",", v.EnumerateArray().Select(x => x.GetInt32()))));
                if (problem == null && vectors != retailVectors) problem = $"triangle {n} vectors {vectors} retail {retailVectors}";
                var colours = string.Join(" ", t.Colours.Select(c => $"{c},{c},{c}"));
                var retailColours = string.Join(" ", prim.GetProperty("colours").EnumerateArray().Select(v => string.Join(",", v.EnumerateArray().Select(x => x.GetInt32()))));
                if (problem == null && colours != retailColours) problem = $"triangle {n} colours {colours} retail {retailColours}";
                var uv = string.Join(" ", t.Uv.Select(c => $"{c.U & 0xff},{c.V & 0xff}"));
                var retailUv = string.Join(" ", prim.GetProperty("uv").EnumerateArray().Select(v => string.Join(",", v.EnumerateArray().Select(x => x.GetInt32()))));
                if (problem == null && uv != retailUv) problem = $"triangle {n} uv {uv} retail {retailUv}";
                // GetTPage(2, 0, x, 100h): 15-bit (bits 7..8 = 2), x / 64, y / 256 in bit 4.
                int page = 2 << 7 | (t.PageX & 0x3ff) >> 6 | (0x100 & 0x100) >> 4;
                if (problem == null && prim.GetProperty("tpage").GetInt32() != page) problem = $"triangle {n} tpage {page:x} retail {prim.GetProperty("tpage").GetInt32():x}";
                if (problem == null && prim.GetProperty("code").GetInt32() != 0x36) problem = $"triangle {n} code {prim.GetProperty("code").GetInt32():x} is not a semi-transparent POLY_GT3";
                triangles++;
            }
            if (problem != null) { failed++; Console.WriteLine($"frame {frame}: {problem}"); }
        }
        failed += Hold(disc, ref frames);
        failed += Order(disc);
        failed += NestedOrder(disc);
        Console.WriteLine($"BATTLEFX_WARP frames={frames} failed={failed} triangles={triangles}");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>c3 54 inside the battle frame (800bac50's task loop -> the step -> 801fc898, whose VSync loop runs in the
    /// opcode): the frame stops right after it; the rest of that task's step and the tasks after it in the list run when the
    /// warp has ended (a: c3 54, e9 1, hold; b: e9 1, hold; e9 adds 2 to the object's x scale +06).</summary>
    private static BattleEffectVm CreateWarpVm(string image)
    {
        byte[] module; using (var disc = Xeno.Disc.XenoDisc.OpenImage(image)) module = disc.DirectoryFile(BattleEffectBanks.ModuleDirectory, 6);
        var vm = new BattleEffectVm(new ShatterCases.Host(new())) { ModuleFile = _ => module, ModuleWanted = 6 };
        vm.StoreVram = (x, y, w, h) => new ushort[w * h]; vm.CaptureDisplay = () => null; vm.UploadVram = (x, y, w, h, words) => { }; vm.ClearVram = (x, y, w, h) => { };
        vm.LoadModule();
        return vm;
    }

    private static BattleEffectTask AddWarpTask(BattleEffectVm vm, string name, byte[] code)
    {
        var t = new BattleEffectTask { Name = name, Code = code, Cursor = 0, Ticker = BattleEffectTicker.EndsWithProgram };
        t.Wait = 1; t.Set32(0x3c, 0x04000000); vm.Add(t);
        return t;
    }

    private static int Order(string image)
    {
        var vm = CreateWarpVm(image);
        var a = AddWarpTask(vm, "a", [0xc3, 0x54, 0xe9, 1, 0, 0x30]); var b = AddWarpTask(vm, "b", [0xe9, 1, 0, 0x30]);
        vm.Frame();
        string at = $"after c3 54: held {vm.FrameHeld} warp {vm.ScreenWarp != null} a {a.ObjectS16(6)} b {b.ObjectS16(6)}";
        int held = 0; while (vm.ScreenWarp != null && held < 1000) { vm.HoldFrame(); held++; }
        string during = $"after the warp: held {vm.FrameHeld} a {a.ObjectS16(6)} b {b.ObjectS16(6)}";
        vm.Frame();
        string after = $"resumed: held {vm.FrameHeld} a {a.ObjectS16(6)} b {b.ObjectS16(6)} waits {a.Wait},{b.Wait}";
        bool ok = at == "after c3 54: held True warp True a 0 b 0" && during == "after the warp: held True a 0 b 0" && after == "resumed: held False a 2 b 2 waits 1,1";
        Console.WriteLine($"BATTLEFX_WARP_ORDER {(ok ? "ok" : "FAILED")} {at}; {during}; {after}");
        return ok ? 0 : 1;
    }

    /// <summary>c3 54 in a nested step: 82 (800c1e5c) restarts the task's animation and steps the new program at once
    /// (800c1ea0 -> 800c11cc); the program's c3 54 runs the warp's VSync loop inside that inner step, so retail holds this
    /// very frame there: neither the rest of the inner step (e9 1) nor the next task (b) runs before the warp ends; then the
    /// inner step goes on, 82's step ends (it left the step), and b runs (a: 82 -> animation 0: c3 54, e9 1, hold; b: e9 1,
    /// hold; e9 adds 2 to the object's x scale +06).</summary>
    private static int NestedOrder(string image)
    {
        var vm = CreateWarpVm(image);
        // The animation bank: header at 0 (flags 0, program at +2 + 6, view table at +4 + 4 -> one entry), program at 8.
        byte[] bank = [0, 0, 6, 0, 4, 0, 0, 0, 0xc3, 0x54, 0xe9, 1, 0, 0x30];
        var a = AddWarpTask(vm, "a", [0x82]); a.Animations = _ => (bank, 0);
        var b = AddWarpTask(vm, "b", [0xe9, 1, 0, 0x30]);
        vm.Frame();
        string at = $"after c3 54: held {vm.FrameHeld} warp {vm.ScreenWarp != null} a {a.ObjectS16(6)} b {b.ObjectS16(6)} outside {vm.WarpOutsideFrame}";
        int held = 0; while (vm.ScreenWarp != null && held < 1000) { vm.HoldFrame(); held++; }
        string during = $"after the warp: held {vm.FrameHeld} a {a.ObjectS16(6)} b {b.ObjectS16(6)}";
        vm.Frame();
        string after = $"resumed: held {vm.FrameHeld} a {a.ObjectS16(6)} b {b.ObjectS16(6)} waits {a.Wait},{b.Wait} a at {a.Cursor}";
        bool ok = at == "after c3 54: held True warp True a 0 b 0 outside 0" && during == "after the warp: held True a 0 b 0" && after == "resumed: held False a 2 b 2 waits 1,1 a at 14";
        Console.WriteLine($"BATTLEFX_WARP_NESTED {(ok ? "ok" : "FAILED")} {at}; {during}; {after}");
        return ok ? 0 : 1;
    }

    /// <summary>c3 54 on the interpreter with module 6 loaded: the two Gear texture places kept (StoreImage), the frame on
    /// screen loaded at (2c0h, 100h) with bit 15 set; the battle frame then held a4h + 3 frames, the last loading the places
    /// back and clearing (0, 0, 320, 448).</summary>
    private static int Hold(string image, ref int frames)
    {
        byte[] module; using (var disc = Xeno.Disc.XenoDisc.OpenImage(image)) module = disc.DirectoryFile(BattleEffectBanks.ModuleDirectory, 6);
        var writes = new System.Collections.Generic.List<string>();
        var vm = new BattleEffectVm(new ShatterCases.Host(new())) { ModuleFile = _ => module, ModuleWanted = 6 };
        vm.StoreVram = (x, y, w, h) => { writes.Add($"store {x:x},{y:x},{w:x},{h:x}"); return new ushort[w * h]; };
        vm.CaptureDisplay = () => { var words = new ushort[320 * 224]; words[5] = 0x1234; return words; };
        vm.UploadVram = (x, y, w, h, words) => writes.Add($"load {x:x},{y:x},{w:x},{h:x} {words[5]:x4} {words.Length}");
        vm.ClearVram = (x, y, w, h) => writes.Add($"clear {x:x},{y:x},{w:x},{h:x}");
        vm.LoadModule();
        var task = new BattleEffectTask { Name = "warp", Code = [0xc3, 0x54, 0, 0], Cursor = 0 };
        vm.Add(task); vm.Execute(task);
        int held = 0; while (vm.ScreenWarp != null && held < 1000) { vm.HoldFrame(); held++; }
        string[] want = ["store 2c0,100,40,100", "store 300,100,40,100", "load 2c0,100,140,e0 9234 71680", "load 2c0,100,40,100 0000 16384", "load 300,100,40,100 0000 16384", "clear 0,0,140,1c0"];
        if (held != BattleScreenWarp.Frames + 3 || !writes.SequenceEqual(want)) { Console.WriteLine($"hold: {held} frames, VRAM {string.Join("; ", writes)}"); return 1; }
        frames += held; return 0;
    }
}
