// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xeno.Battle;

namespace Xeno.Tests.BattleFx;

/// <summary>`cases FILE`: each retail case (retail/retail_effect_cases.py: one instruction of 800c11cc in the MIPS sandbox)
/// run through the C# interpreter on the same task record and bank; the record bytes (pointer fields excluded) and the
/// cursor must match.</summary>
internal static class RetailCases
{
    private static readonly int[] Pointers = [0x20, 0x24, 0x44, 0x48, 0x4c, 0x50, 0x54, 0x58, 0x60, 0x64, 0x68, 0x6c, 0x70, 0x74, 0x7c, 0x88];

    internal sealed class Host(int random) : BattleEffectHostBase(() => random)
    {
        public override int ActionResult(BattleEffectTask task) => throw new InvalidOperationException("no action in a retail case");
        public override void GearAnimation(int slot, int sourceMask, int animation) => throw new InvalidOperationException("no Gear in a retail case");
    }

    public static int Run(string path, string disc = "/home/virant/dev/wol/xeno/disc1.bin")
    {
        // The kernel arctangent table (8004b32c) of the boot executable, for the handlers that aim (88, 89).
        Xeno.Battling.BattlingArctangent arctangent; using (var image = Xeno.Disc.XenoDisc.OpenImage(disc)) arctangent = Xeno.Battling.BattlingArctangent.FromExecutable(image.Executable());
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        int total = 0, failed = 0, errors = 0; var perOp = new SortedDictionary<int, (int Pass, int Fail)>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            int op = item.GetProperty("op").GetInt32(); total++;
            var task = new BattleEffectTask { Name = "case", Code = Convert.FromHexString(item.GetProperty("bank").GetString()!), Cursor = item.GetProperty("at").GetInt32(), Window = item.GetProperty("window").GetInt32(), ViewTable = item.GetProperty("view").GetInt32() };
            Convert.FromHexString(item.GetProperty("record").GetString()!).CopyTo(task.Record, 0);
            task.AliasTable = item.GetProperty("aliases").GetInt32();
            // Return addresses on the local stack are pointers in retail and bank offsets here: 85 pops one e2 pushed.
            int bankBase = item.GetProperty("base").GetInt32();
            int popped = task.LocalStack;
            void Shift(int delta, int? at = null) { int sp = 0x8e + (at ?? task.LocalStack); int value = task.Record[sp] | task.Record[sp + 1] << 8 | task.Record[sp + 2] << 16; value += delta; task.Record[sp] = (byte)value; task.Record[sp + 1] = (byte)(value >> 8); task.Record[sp + 2] = (byte)(value >> 16); }
            if (op == 0x85) Shift(-bankBase);
            // A kernel-step case (retail_kernel_step_cases.py: 800248d4 with 800591ad clear) runs on the same interpreter with
            // the overlay step off and the frame skip it ran with; a case retail could not finish (pointers it lacks) is
            // counted apart.
            bool kernel = item.TryGetProperty("step", out var step) && step.GetString() == "kernel";
            if (item.TryGetProperty("error", out var fault) && fault.ValueKind == JsonValueKind.String) { errors++; continue; }
            var vm = new BattleEffectVm(new Host(item.GetProperty("random").GetInt32())) { Arctangent = arctangent, OverlayStep = !kernel, FrameSkip = item.TryGetProperty("skip", out var skip) ? skip.GetInt32() : 0 };
            if (item.TryGetProperty("travel", out var travel)) task.Travel = Convert.FromHexString(travel.GetString()!);
            // Kernel-step cases give the task an owner (+74) record and, for bd, the common bank (8006be20).
            if (item.TryGetProperty("target", out var owner)) { task.Target = new BattleEffectTask { Name = "case owner" }; Convert.FromHexString(owner.GetString()!).CopyTo(task.Target.Record, 0); }
            if (item.TryGetProperty("common", out var common)) vm.CommonBank = new Xeno.Disc.SpriteBank(Convert.FromHexString(common.GetString()!));
            var uploads = new List<string>();
            vm.UploadVram = (x, y, w, h, words) => uploads.Add($"{x},{y},{w},{h},{string.Concat(words.Select(word => $"{word & 0xff:x2}{word >> 8:x2}"))}");
            string problem = "";
            try { vm.Execute(task); }
            catch (BattleEffectException error) { problem = error.Message; }
            if (op == 0xe2 && problem == "") Shift(bankBase);
            if (op == 0x85) Shift(bankBase, popped);
            var expected = Convert.FromHexString(item.GetProperty("after").GetString()!);
            foreach (int pointer in Pointers) for (int b = 0; b < 4; b++) task.Record[pointer + b] = 0;
            if (problem == "")
            {
                var differences = Enumerable.Range(0, BattleEffectTask.RecordSize).Where(i => expected[i] != task.Record[i]).Select(i => $"+{i:x2} {task.Record[i]:x2}!={expected[i]:x2}").ToList();
                int cursor = item.GetProperty("cursor").GetInt32();
                if (cursor != task.Cursor) differences.Add($"cursor {task.Cursor:x}!={cursor:x}");
                if (op == 0x8f && vm.SignalRaised != (item.GetProperty("signal").GetInt32() != 0)) differences.Add("800c3624");
                if (op == 0xa7 && (task.Code[item.GetProperty("at").GetInt32() + 1] & 0x80) != 0 && vm.GlobalPause != item.GetProperty("global_pause").GetInt32()) differences.Add("80059428");
                if (item.TryGetProperty("travel_after", out var travelAfter) && !Convert.FromHexString(travelAfter.GetString()!).AsSpan().SequenceEqual(task.Travel)) differences.Add("travel record +7c");
                if (item.TryGetProperty("uploads", out var retailUploads) && op == 0xfc)
                {
                    var expectedUploads = retailUploads.EnumerateArray().Select(u => $"{u[0].GetInt32()},{u[1].GetInt32()},{u[2].GetInt32()},{u[3].GetInt32()},{u[4].GetString()}").ToList();
                    if (!expectedUploads.SequenceEqual(uploads)) differences.Add($"LoadImage {string.Join(';', uploads)} != {string.Join(';', expectedUploads)}");
                }
                if (op is 0xf5 or 0xf6 && item.GetProperty("model_at").GetInt32() != task.ModelAt) differences.Add($"object +34 model {task.ModelAt:x} != {item.GetProperty("model_at").GetInt32():x}");
                if (op == 0x8d && (vm.ModelTexturePage != item.GetProperty("model_page").GetInt32() || vm.ModelTextureMode != item.GetProperty("model_mode").GetInt32())) differences.Add($"80059310/80050108 {vm.ModelTexturePage:x}/{vm.ModelTextureMode}");
                var objectAfter = Convert.FromHexString(item.GetProperty("object_after").GetString()!);
                for (int i = 0; i < 0xc; i++) if (objectAfter[i] != task.Object[i]) { differences.Add($"object+{i:x} {task.Object[i]:x2}!={objectAfter[i]:x2}"); break; }
                // Cases recorded with the whole object: type 15's light words +44..+51 too.
                if (objectAfter.Length >= 0x52) for (int i = 0x44; i < 0x52; i++) if (objectAfter[i] != task.Object[i]) { differences.Add($"object+{i:x} {task.Object[i]:x2}!={objectAfter[i]:x2}"); break; }
                if (differences.Count > 0) problem = string.Join(' ', differences.Take(8));
            }
            var (pass, fail) = perOp.GetValueOrDefault(op);
            if (problem == "") perOp[op] = (pass + 1, fail);
            else { perOp[op] = (pass, fail + 1); failed++; if (fail < 2) Console.WriteLine($"CASE op {op:x2}: {problem}"); }
        }
        Console.WriteLine($"BATTLEFX_CASES cases={total - errors} failed={failed} retail_unfinished={errors} opcodes={perOp.Count} " + string.Join(' ', perOp.Select(kv => $"{kv.Key:x2}:{kv.Value.Pass}/{kv.Value.Pass + kv.Value.Fail}")));
        return failed == 0 ? 0 : 1;
    }
}
