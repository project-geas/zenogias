// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xeno.Battle;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Tests.GearVm;

/// <summary>`lights ORACLE.json [ORACLE.json...]` (retail/retail_gear_lights.py): the Gear draw's light state against the
/// port, from the same inputs: the pulse (800a9a50: 800c3b7c, 800c3b80, the pulsing back colour; <see
/// cref="BattleGears.PulseOf"/>, <see cref="BattleGears.PulseColour"/>), each Gear's BK (800a9e84..800a9ec8 by 800c3d14), the
/// point lights' positions (800a44c0, <see cref="BattleGears.PlaceLight"/>), the light matrix's rows 1 / 2 (8009f8f4,
/// <see cref="BattleGears.LightRow"/>) and the enemy Gears' texture places (801e6314 -> 800a8bf0,
/// <see cref="GearRigSource.EnemyTexturePlaces"/>). `abilitykinds DISC`: the ability resources whose kind (800b7d70) is not 0.</summary>
internal static class LightCases
{
    private static byte[] Hex(JsonElement e, string name) => PacketCases.Hex(e, name);
    private static short S16(byte[] b, int at) => Xeno.XenoBinary.S16(b, at);

    private static GearRibbon Light(byte[] block, int n)
    {
        int at = 0x14 * n; var r = new GearRibbon { Width = (ushort)S16(block, at + 6), Owner = S16(block, at + 0x10), Bone = S16(block, at + 0x12) };
        for (int i = 0; i < 3; i++) { r.Offset[i] = S16(block, at + 8 + 2 * i); r.Position[i] = S16(block, at + 2 * i); }
        return r;
    }

    private static GearSkeleton Skeleton(byte[] bytes)
    {
        var s = new GearSkeleton(bytes.Length / GearSkeleton.RecordSize); bytes.AsSpan(0, s.Records.Length).CopyTo(s.Records); return s;
    }

    public static int Run(string[] paths)
    {
        int pulses = 0, backs = 0, pulsing = 0, places = 0, lit = 0, owned = 0, rows = 0, litRows = 0, setups = 0, failed = 0;
        void Fail(string what) { failed++; if (failed <= 15) Console.WriteLine($"GEARVM_LIGHTS_DIFF {what}"); }
        foreach (string path in paths)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            string file = Path.GetFileName(path);
            byte[]? back = null, arena = null; byte[]? roster = null;
            foreach (var e in document.RootElement.GetProperty("events").EnumerateArray())
            {
                string op = e.GetProperty("op").GetString()!; int frame = e.GetProperty("frame").GetInt32();
                string name = $"{file} {op} frame {frame}";
                switch (op)
                {
                    case "pulse":
                    {
                        pulses++;
                        short angle = unchecked((short)(e.GetProperty("angle_before").GetInt32() + 0x80));
                        short pulse = BattleGears.PulseOf(angle);
                        back = Hex(e, "back"); arena = Hex(e, "arena");
                        if ((ushort)angle != e.GetProperty("angle").GetInt32()) Fail($"{name}: 800c3b7c port {(ushort)angle:x} retail {e.GetProperty("angle").GetInt32():x}");
                        if (pulse != e.GetProperty("pulse").GetInt32()) Fail($"{name}: 800c3b80 port {pulse} retail {e.GetProperty("pulse").GetInt32()}");
                        for (int i = 0; i < 3; i++)
                        {
                            byte port = BattleGears.PulseColour(pulse, 0x20, arena[i]);
                            if (port != back[i]) Fail($"{name}: back byte {i} port {port:x2} retail {back[i]:x2} (arena {arena[i]:x2}, pulse {pulse})");
                        }
                        break;
                    }
                    case "lights":
                    {
                        places++;
                        var before = Hex(e, "before"); var after = Hex(e, "after"); var owners = e.GetProperty("owners").EnumerateArray().ToArray();
                        var g = new GteRegisters();
                        for (int n = 0; n < 2; n++)
                        {
                            var light = Light(before, n);
                            if ((short)light.Width != 0) { lit++; if (light.Owner >= 0) owned++; }
                            GearSkeleton? Owner(int slot) => owners[n].ValueKind == JsonValueKind.Object && owners[n].TryGetProperty("skel", out var sk) ? Skeleton(Convert.FromHexString(sk.GetString()!)) : null;
                            BattleGears.PlaceLight(light, Owner, g);
                            for (int i = 0; i < 3; i++)
                                if ((short)light.Position[i] != S16(after, 0x14 * n + 2 * i)) Fail($"{name}: light {n} position {i} port {light.Position[i]} retail {S16(after, 0x14 * n + 2 * i)} (width {light.Width:x}, owner {light.Owner}, bone {light.Bone})");
                        }
                        if (!before.AsSpan(6, 0xe).SequenceEqual(after.AsSpan(6, 0xe)) || !before.AsSpan(0x1a).SequenceEqual(after.AsSpan(0x1a))) Fail($"{name}: 800a44c0 wrote past the positions");
                        break;
                    }
                    case "gear":
                    {
                        int slot = e.GetProperty("slot").GetInt32(), mask = e.GetProperty("mask").GetInt32();
                        var bk = e.GetProperty("bk").EnumerateArray().Select(v => Convert.ToUInt32(v.GetString()!, 16)).ToArray();
                        if (back != null && arena != null)
                        {
                            backs++; bool p = slot < 16 && (mask >> slot & 1) != 0; if (p) pulsing++;
                            var want = p ? back : arena;
                            for (int i = 0; i < 3; i++) if (bk[i] != (uint)want[i] << 4) Fail($"{name} slot {slot}: BK {i} port {(uint)want[i] << 4:x} retail {bk[i]:x} (800c3d14 {mask:x})");
                        }
                        if (e.TryGetProperty("rows", out var r))
                        {
                            rows++;
                            var retail = Convert.FromHexString(r.GetString()!); var points = Hex(e, "points"); var root = Skeleton(Hex(e, "root"));
                            for (int n = 0; n < 2; n++)
                            {
                                var light = Light(points, n); if ((short)light.Width != 0) litRows++;
                                var (x, y, z) = BattleGears.LightRow(light, e.GetProperty("scale").GetInt32(), e.GetProperty("lift").GetInt32(), root);
                                short[] port = [x, y, z];
                                for (int i = 0; i < 3; i++) if (port[i] != S16(retail, 6 * n + 2 * i)) Fail($"{name} slot {slot}: light row {n + 1} column {i} port {port[i]} retail {S16(retail, 6 * n + 2 * i)}");
                            }
                        }
                        break;
                    }
                    case "roster": roster = Hex(e, "bytes"); break;
                    case "setup":
                    {
                        if (e.GetProperty("ra").GetString() != "801e65d0") break;
                        if (roster == null) { Fail($"{name}: an enemy set-up before the roster (801e6314)"); break; }
                        setups++;
                        var types = e.GetProperty("types").EnumerateArray().Select(v => v.GetInt32()).ToArray();
                        int slot = e.GetProperty("slot").GetInt32();
                        var args = e.GetProperty("args").EnumerateArray().Select(v => v.GetInt32()).ToArray();
                        var map = GearRigSource.EnemyTexturePlaces(roster, s => types[s] == 0xff ? -1 : types[s]);
                        if (!map.TryGetValue(slot, out var place)) { Fail($"{name}: slot {slot} set up (types {string.Join(",", types)}), the port gives it no place"); break; }
                        if (place.X != args[0] || place.Y != args[1] || place.ClutX != args[2] || place.ClutY != args[3])
                            Fail($"{name}: slot {slot} place port ({place.X:x}, {place.Y:x}, {place.ClutX:x}, {place.ClutY:x}) retail ({args[0]:x}, {args[1]:x}, {args[2]:x}, {args[3]:x})");
                        break;
                    }
                }
            }
        }
        Console.WriteLine($"GEARVM_LIGHTS pulses={pulses} backs={backs} pulsing={pulsing} placements={places} lit={lit} owned={owned} rows={rows} lit_rows={litRows} enemy_setups={setups} failed={failed}");
        return failed == 0 && pulses > 0 && backs > 0 ? 0 : 1;
    }

    /// <summary>The ability resources (directory 14 file 2a + 20h) whose kind, part 1's first u16 &gt;&gt; 12 &amp; 3 (800b7d70), is
    /// not 0: the ones 800b7d78..800b7df8 change the party for.</summary>
    public static int Kinds(string image)
    {
        using var disc = XenoDisc.OpenImage(image);
        int read = 0;
        for (int resource = 0; resource < 0x200; resource++)
        {
            byte[] data;
            try { data = BattleEffectBanks.Ability(disc, resource).Data; } catch (Exception) { continue; }
            read++;
            int part = BitConverter.ToInt32(data, 4);
            if (part < 0 || part + 2 > data.Length) { Console.WriteLine($"ABILITY_KIND {resource:x} part 1 outside ({part:#x})"); continue; }
            int kind = BitConverter.ToUInt16(data, part) >> 12 & 3;
            if (kind != 0) Console.WriteLine($"ABILITY_KIND {resource:x} kind {kind}");
        }
        Console.WriteLine($"ABILITY_KINDS read={read}");
        return 0;
    }
}
