// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xeno.Battle;

namespace Xeno.Tests.BattleFx;

/// <summary>`shattercases FILE`: each retail case (retail/retail_shatter_cases.py: 800b6a7c with module 3's 801fc4c4 in the
/// MIPS sandbox) run as an f9 1d instruction on the C# interpreter with module 3 loaded: the fragment bytes, their count,
/// the life, the kept matrix, the kernel randoms used, and the cleared model must match; then every case's drawing is
/// ticked to its end and the frame count checked against the life.</summary>
internal static class ShatterCases
{
    internal sealed class Host(Queue<int> randoms) : BattleEffectHostBase(() => randoms.Count > 0 ? randoms.Dequeue() : throw new InvalidOperationException("the C# shatter drew more kernel randoms than retail"))
    {
        public override int ActionResult(BattleEffectTask task) => throw new InvalidOperationException("no action in a retail case");
        public override void GearAnimation(int slot, int sourceMask, int animation) => throw new InvalidOperationException("no Gear in a retail case");
    }

    public static int Run(string path, string disc)
    {
        Xeno.Battling.BattlingArctangent arctangent; byte[] module;
        using (var image = Xeno.Disc.XenoDisc.OpenImage(disc)) { arctangent = Xeno.Battling.BattlingArctangent.FromExecutable(image.Executable()); module = image.DirectoryFile(BattleEffectBanks.ModuleDirectory, 3); }
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        int total = 0, failed = 0, fragments = 0;
        foreach (var item in document.RootElement.EnumerateArray())
        {
            total++;
            var tmd = Convert.FromHexString(item.GetProperty("tmd").GetString()!);
            var record = Convert.FromHexString(item.GetProperty("record").GetString()!);
            // The instruction f9 1d with s16 0eh: the record 0eh past the offset word (as the sandbox's operand + 10h).
            var code = new byte[0x20 + tmd.Length];
            code[0] = 0xf9; code[1] = 0x1d; code[2] = 0x0e; code[3] = 0; record.CopyTo(code, 0x10); tmd.CopyTo(code, 0x20);
            var randoms = new Queue<int>(item.GetProperty("randoms").EnumerateArray().Select(e => e.GetInt32()));
            int retailUsed = randoms.Count;
            var vm = new BattleEffectVm(new Host(randoms)) { Arctangent = arctangent, ModuleFile = _ => module, ModuleWanted = 3 };
            vm.LoadModule();
            var task = new BattleEffectTask { Name = "case", Code = code, Cursor = 0, Model = code, ModelAt = 0x20, ModelKind = SpriteModelKind.Tmd };
            Convert.FromHexString(item.GetProperty("matrix").GetString()!).CopyTo(task.Object, 0xc);
            task.Set8(0x8c, 0x10); vm.Add(task);
            string? problem = null;
            try
            {
                vm.Execute(task);
                var drawing = vm.Tasks.Select(t => t.ModuleDrawing).OfType<BattleShatterDrawing>().Single();
                if (drawing.Count != item.GetProperty("count").GetInt32()) problem = $"count {drawing.Count} retail {item.GetProperty("count").GetInt32()}";
                else if (drawing.Life != item.GetProperty("life").GetInt32()) problem = $"life {drawing.Life} retail {item.GetProperty("life").GetInt32()}";
                else if (Convert.ToHexString(drawing.Matrix).ToLowerInvariant() != item.GetProperty("kmatrix").GetString()) problem = "matrix copy differs";
                else if (randoms.Count != 0) problem = $"used {retailUsed - randoms.Count} randoms, retail {retailUsed}";
                else if (task.Model != null) problem = "the model stays on the drawing object";
                else
                {
                    var expected = Convert.FromHexString(item.GetProperty("fragments").GetString()!);
                    for (int at = 0; at < expected.Length && problem == null; at++)
                        if (expected[at] != drawing.Fragments[at]) problem = $"fragment {at / BattleShatterDrawing.FragmentSize} byte +{at % BattleShatterDrawing.FragmentSize:x2}: {drawing.Fragments[at]:x2} retail {expected[at]:x2}";
                    fragments += drawing.Count;
                    int life = drawing.Life, ticks = 0; while (!drawing.Tick()) ticks++;
                    if (ticks != life) problem ??= $"the drawing ended after {ticks} ticks, life {life}";
                }
            }
            catch (BattleEffectException error) { problem = error.Message; }
            if (problem != null) { failed++; if (failed <= 10) Console.WriteLine($"case {total - 1} (file {item.GetProperty("file").GetInt32()} at {item.GetProperty("at").GetInt32():x}): {problem}"); }
        }
        Console.WriteLine($"BATTLEFX_SHATTER cases={total} failed={failed} fragments={fragments}");
        return failed == 0 ? 0 : 1;
    }
}
