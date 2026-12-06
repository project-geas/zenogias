// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Battle;

/// <summary>
/// The colours in a TMD effect model's two GPU packet buffers (drawing object +2c / +30, built by 800b1720 at f3), per
/// primitive and corner (r, g, b), as the draws leave them. The shatter (f9 1d) keeps buffer +2c and draws it with its
/// colours as they are (801fc1a8 writes corners only).
/// <list type="bullet">
/// <item>800b1720: a lit textured primitive 80h, 80h, 80h (800b19f8 / 800b1bf0 / 800b1ac4 / 800b1cd4); the others the
/// TMD's colours (<see cref="Prepared"/>).</item>
/// <item>Type 15's recolour 800b2aec (f2 80020fc8 -> 800210e0, while the drawing object has a model and +40 bit 1 is clear):
/// both buffers, each colour of the TMD (lit textured: 80h) plus the object's colour words +38 / +3a / +3c, clamped to
/// 0..ffh (80021ad8); lit untextured primitives are left (<see cref="Recolour"/>).</item>
/// <item>Type 7's draw 800257f0 -> 800b1f6c, into the buffer of the frame ([gp+188]): lit F3 / F4 (TMD normal at +8),
/// FT3 (+10h) take NormalColor (8004a19c: NCS) at packet +4, lit GT3 NormalColor3 (8004a1b8: NCT of the normals at +10h,
/// +14h, +18h) at +4, +10h, +1ch; the other lit kinds and every unlit one keep their colours (<see cref="Light"/>). With
/// +40 bit 1 the draw first sets the lights (80025840..800258e0): the colour matrix 8004fd80 with its first column the
/// object's +4c / +4e / +50, the light matrix 8004fda0 x RotMatrix(object +44..+48) x the object matrix +0c, the back
/// colour 20h (<see cref="Lights"/>).</item>
/// </list>
/// </summary>
public static class BattleModelPackets
{
    /// <summary>Three bytes per corner, four corners per primitive.</summary>
    public const int Stride = 12;

    /// <summary>The packets as 800b1720 builds them: a lit textured primitive 80h each, else the TMD's colour per corner (one
    /// colour repeated when flat); a primitive without colours 80h (textured) or ffh.</summary>
    public static byte[] Prepared(TmdObject model)
    {
        var colours = new byte[model.Primitives.Length * Stride];
        for (int n = 0; n < model.Primitives.Length; n++)
        {
            var p = model.Primitives[n];
            for (int k = 0; k < 4; k++)
                for (int c = 0; c < 3; c++)
                {
                    byte value;
                    if (p.Textured && p.Lit) value = 0x80;
                    else if (p.Colors.Length == 0) value = (byte)(p.Textured ? 0x80 : 0xff);
                    else value = p.Colors[Math.Min(k, p.Colors.Length / 3 - 1) * 3 + c];
                    colours[n * Stride + k * 3 + c] = value;
                }
        }
        return colours;
    }

    /// <summary>800b2aec on one buffer: every polygon but the lit untextured ones takes its TMD colours (lit textured: 80h)
    /// plus (<paramref name="red"/>, <paramref name="green"/>, <paramref name="blue"/>), each clamped to 0..ffh.</summary>
    public static void Recolour(TmdObject model, byte[] colours, int red, int green, int blue)
    {
        int[] add = [red, green, blue];
        for (int n = 0; n < model.Primitives.Length; n++)
        {
            var p = model.Primitives[n];
            if (p.Kind != TmdPrimitiveKind.Polygon || p.Lit && !p.Textured) continue;
            for (int k = 0; k < 4; k++)
                for (int c = 0; c < 3; c++)
                {
                    int source = p.Lit ? 0x80 : p.Colors.Length == 0 ? 0 : p.Colors[Math.Min(k, p.Colors.Length / 3 - 1) * 3 + c];
                    colours[n * Stride + k * 3 + c] = (byte)Math.Clamp(source + add[c], 0, 0xff);
                }
        }
    }

    /// <summary>The GTE's light state for a lit draw: light matrix, colour matrix and back colour (RBK, GBK, BBK as the
    /// registers hold them: SetBackColor 8004a0ec stores each &lt;&lt; 4).</summary>
    public readonly record struct LightState(GteMatrix Light, GteMatrix Colour, int BackRed, int BackGreen, int BackBlue);

    /// <summary>The executable's light matrix 8004fda0 and colour matrix 8004fd80 (3 x 3 s16 each).</summary>
    public readonly record struct StaticLights(GteMatrix Light, GteMatrix Colour)
    {
        public static StaticLights FromExecutable(byte[] executable)
        {
            if (executable.Length < 2048 + 28) throw new System.IO.InvalidDataException("The boot executable has no header.");
            GteMatrix At(uint address)
            {
                int offset = Xeno.Disc.XenoExecutable.FileOffset(executable, address);
                if (offset < 2048 || offset + 18 > executable.Length) throw new System.IO.InvalidDataException($"The matrix {address:x8} lies outside the boot executable.");
                short S(int i) => BinaryPrimitives.ReadInt16LittleEndian(executable.AsSpan(offset + i * 2));
                return new(S(0), S(1), S(2), S(3), S(4), S(5), S(6), S(7), S(8), 0, 0, 0);
            }
            return new(At(0x8004fda0), At(0x8004fd80));
        }
    }

    /// <summary>80025840..800258e0: the lights a type-7 draw with +40 bit 1 sets: colour matrix 8004fd80 with column 0 =
    /// object +4c / +4e / +50, light matrix MulMatrix0(8004fda0, MulMatrix0(RotMatrix(object +44..+48), object +0c)), back
    /// colour (20h, 20h, 20h).</summary>
    public static LightState Lights(StaticLights statics, BattleEffectTask task)
    {
        var c = statics.Colour;
        var colour = c with { M11 = (short)task.ObjectS16(0x4c), M21 = (short)task.ObjectS16(0x4e), M31 = (short)task.ObjectS16(0x50) };
        var rotation = PsxGte.RotMatrix((short)task.ObjectS16(0x44), (short)task.ObjectS16(0x46), (short)task.ObjectS16(0x48));
        var light = PsxGte.MulMatrix(statics.Light, PsxGte.MulMatrix(rotation, BattleEffectVm.ObjectMatrix(task)));
        return new(light with { TX = 0, TY = 0, TZ = 0 }, colour, 0x20 << 4, 0x20 << 4, 0x20 << 4);
    }

    /// <summary>NCS (sf = 1, lm = 1) of one normal: IR = (LLM N) &gt;&gt; 12 clamped to 0..7fffh; MAC = (BK &lt;&lt; 12 + LCM IR)
    /// &gt;&gt; 12, clamped likewise; the colour MAC / 16 clamped to 0..ffh.</summary>
    public static (byte R, byte G, byte B) NormalColour(in LightState lights, int x, int y, int z)
    {
        Span<long> ir = stackalloc long[3];
        for (int row = 0; row < 3; row++)
            ir[row] = Math.Clamp(((long)lights.Light[row, 0] * x + (long)lights.Light[row, 1] * y + (long)lights.Light[row, 2] * z) >> 12, 0, 0x7fff);
        int[] back = [lights.BackRed, lights.BackGreen, lights.BackBlue];
        Span<byte> rgb = stackalloc byte[3];
        for (int row = 0; row < 3; row++)
        {
            long mac = ((long)back[row] * 0x1000 + lights.Colour[row, 0] * ir[0] + lights.Colour[row, 1] * ir[1] + lights.Colour[row, 2] * ir[2]) >> 12;
            mac = Math.Clamp(mac, 0, 0x7fff);
            rgb[row] = (byte)Math.Clamp(mac >> 4, 0, 0xff);
        }
        return (rgb[0], rgb[1], rgb[2]);
    }

    /// <summary>800b1f6c's colours on one buffer: lit F3, F4 and FT3 take the colour of their normal at every corner (the
    /// packet's one colour), lit GT3 the colour of each corner's normal.</summary>
    public static void Light(TmdObject model, byte[] colours, in LightState lights)
    {
        for (int n = 0; n < model.Primitives.Length; n++)
        {
            var p = model.Primitives[n];
            if (p.Kind != TmdPrimitiveKind.Polygon || !p.Lit || p.Normals.Length == 0) continue;
            int key = p.Mode & 0x1c;
            bool flat = key is 0x00 or 0x08 or 0x04, gouraudTextured = key == 0x14;
            if (!flat && !gouraudTextured) continue;
            for (int k = 0; k < (flat ? 4 : 3); k++)
            {
                int normal = p.Normals[flat ? 0 : Math.Min(k, p.Normals.Length - 1)] * 3;
                var (r, g, b) = NormalColour(lights, model.Normals[normal], model.Normals[normal + 1], model.Normals[normal + 2]);
                int at = n * Stride + k * 3; colours[at] = r; colours[at + 1] = g; colours[at + 2] = b;
            }
        }
    }
}
