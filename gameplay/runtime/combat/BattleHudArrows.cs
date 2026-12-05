// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Menu;

namespace Xeno.Combat;

/// <summary>
/// The four target arrows of the battle HUD (the block at [800c3e24]): one POLY_G3 per direction (0 right, 1 down, 2 left,
/// 3 up), double-buffered (1ch bytes a copy, 38h an arrow), shown while a target is chosen (the attack page 8008189c, the
/// lists' target selection 80085084) toward each direction in which another target can be reached.
/// <list type="bullet">
/// <item>80077698 (built when a target choice opens: 800811d0 the attack page, 8008bfac the Items, 8008b580 the techniques,
/// 8008d1c4 the Special Options, 8008ca20 the Combo list): the block cleared (8003f8e8, ech bytes), each copy SetPolyG3
/// (80043c74) with colour 0 (ffh, 0, 0), colours 1 and 2 (40h, 0, 0) and the arrow's corners: right (c0h, 70h) (b0h, 78h)
/// (b0h, 68h), down (a0h, 90h) (98h, 80h) (a8h, 80h), left (80h, 70h) (90h, 68h) (90h, 78h), up (a0h, 50h) (98h, 60h)
/// (a8h, 60h); then +e0h (the pulse) ffh, +e5h (falling) 1, +e4h the frame's buffer index (800ccb34), work2 + c6h set.</item>
/// <item>80077980: work2 + c6h cleared (no arrows).</item>
/// <item>+e6h + direction: the arrow shown, written by the target choosers (8008189c / 80085278: 80084854(target,
/// direction) is not the current target).</item>
/// <item>80074d4c (each mode-1 HUD frame, after the lists 800745ec): while work2 + c6h the pulse steps 4 down to 40h and 4
/// up to ffh (from 100h it turns at fch), then each shown arrow of copy +e4h takes the pulse as its colour 0's red and is
/// linked.</item>
/// </list>
/// </summary>
public sealed class BattleHudArrows
{
    private static readonly (int X, int Y)[][] Corners =
    [
        [(0xc0, 0x70), (0xb0, 0x78), (0xb0, 0x68)],
        [(0xa0, 0x90), (0x98, 0x80), (0xa8, 0x80)],
        [(0x80, 0x70), (0x90, 0x68), (0x90, 0x78)],
        [(0xa0, 0x50), (0x98, 0x60), (0xa8, 0x60)],
    ];

    /// <summary>work2 + c6h.</summary>
    public bool Enabled { get; private set; }
    /// <summary>+e6h..+e9h.</summary>
    public bool[] Shown { get; } = new bool[4];
    /// <summary>+e0h, +e5h, +e4h.</summary>
    public int Pulse { get; private set; } = 0xff;
    public bool Falling { get; private set; } = true;
    public int Buffer { get; private set; }

    /// <summary>80077698 with the frame's buffer index.</summary>
    public void Build(int buffer)
    {
        Pulse = 0xff; Falling = true; Buffer = buffer & 0xff; Enabled = true;
    }

    /// <summary>work2 + c6h written: 80077980 clears it; the lists' target choosers set it around 80085084 (8008be10,
    /// 8008b3e8, 8008cf28, 8008cb64) and clear it when the choice is cancelled.</summary>
    public void Enable(bool enabled) => Enabled = enabled;

    /// <summary>The target choosers' write of +e6h + direction.</summary>
    public void Show(int direction, bool shown)
    {
        if ((uint)direction > 3) throw new ArgumentOutOfRangeException(nameof(direction));
        Shown[direction] = shown;
    }

    /// <summary>80074d4c.</summary>
    public void Link(MenuOrderTable table, int entry)
    {
        if (!Enabled) return;
        if (Falling) { Pulse -= 4; if (Pulse < 0x40) { Falling = false; Pulse = 0x40; } }
        else { Pulse += 4; if (Pulse >= 0x100) { Falling = true; Pulse = 0xfc; } }
        for (int arrow = 0; arrow < 4; arrow++)
        {
            if (!Shown[arrow]) continue;
            var c = Corners[arrow];
            table.Add(entry, new MenuPacket([0x30000000u | (uint)(Pulse & 0xff), PsxMath.PackPoint(c[0].X, c[0].Y), 0x40, PsxMath.PackPoint(c[1].X, c[1].Y), 0x40, PsxMath.PackPoint(c[2].X, c[2].Y)]));
        }
    }
}
