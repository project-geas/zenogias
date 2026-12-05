// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Battling;
using Xeno.Field;

namespace Xeno.Menu;

/// <summary>
/// The menu program's screen matrix (work+1d8h angles, work+1e0h translation, work+329h the zoom's state), stepped once a
/// frame by 801d1d40 from the frame routine 801c7bf4 (801c7c88) before the elements link: RotMatrix 8003f738 of the angles,
/// TransMatrix 80049d9c of the translation, set as the GTE's rotation and translation (80049efc / 80049f8c). The elements an
/// entry's screen draws through it (the page 801ce198 and the pieces built like it) are projected by RotTransPers4 from their
/// vertices (801c851c: x - a0h, y - 70h, z 0) with SetGeomOffset(160, 112) and SetGeomScreen(512) (8001be14): with the
/// angles 0 and the distance 200h a vertex lands on its place.
/// <list type="bullet">
/// <item>The launcher's set-up (8001bef8) starts the distance at 800h: the top level holds the matrix far (a quarter size).</item>
/// <item>801d1e80 (an entry opens, sound 5bh): state 3; the step then sets the distance to 800h, angles and x, y 0, state 1.
/// State 1: angle x += 7ch and the distance -= 30h a frame; once below 200h: 200h, angles 0, state 0.</item>
/// <item>801d1eb0 (an entry closes, sound 5ch): state 4; the step sets the distance 200h, angles and x, y 0, state 2.
/// State 2: angle y -= 60h and the distance += 40h a frame; state 0 once it reaches e00h (the angles are left).</item>
/// </list>
/// </summary>
public sealed class MenuScreenMatrix
{
    public const int Far = 0x800, NearDistance = 0x200;
    public int State { get; private set; }
    public short AngleX { get; private set; }
    public short AngleY { get; private set; }
    public short AngleZ { get; private set; }
    public int Distance { get; private set; } = Far;

    /// <summary>A copy of the matrix as it stands (the start of an entry's opening or closing).</summary>
    public MenuScreenMatrix Clone() => (MenuScreenMatrix)MemberwiseClone();

    /// <summary>The matrix an entry's loop runs with: the zoom done (angles 0, distance 200h).</summary>
    public static MenuScreenMatrix Near() { var matrix = new MenuScreenMatrix(); matrix.ZoomIn(); while (!matrix.Settled || matrix.Distance != NearDistance) matrix.Step(); return matrix; }

    /// <summary>801d1e80: the entry's zoom in.</summary>
    public void ZoomIn() => State = 3;
    /// <summary>801d1eb0: the entry's zoom out.</summary>
    public void ZoomOut() => State = 4;
    /// <summary>The zoom has finished (work+329h is 0).</summary>
    public bool Settled => State == 0;

    /// <summary>801d1d40: one frame's step of the zoom.</summary>
    public void Step()
    {
        switch (State)
        {
            case 3 or 4:
                Distance = State == 3 ? Far : NearDistance;
                AngleX = AngleY = AngleZ = 0;
                State = State == 3 ? 1 : 2;
                break;
            case 1:
                AngleX = (short)(AngleX + 0x7c); Distance -= 0x30;
                if (Distance < NearDistance) { Distance = NearDistance; AngleX = AngleY = AngleZ = 0; State = 0; }
                break;
            case 2:
                AngleY = (short)(AngleY - 0x60); Distance += 0x40;
                if (Distance >= 0xe00) State = 0;
                break;
        }
    }

    /// <summary>The GTE matrix 801d1d40 sets: RotMatrix(angles) with the translation (0, 0, distance).</summary>
    public GteMatrix Matrix => PsxGte.RotMatrix(AngleX, AngleY, AngleZ) with { TX = 0, TY = 0, TZ = Distance };

    /// <summary>One vertex (the place's x - a0h, y - 70h, z 0) through the matrix: RTPS with H 200h, offset (160, 112).</summary>
    public (int X, int Y) Point(int x, int y)
    {
        var p = FieldProjection.Rtps(Matrix, ((short)(x - 0xa0), (short)(y - 0x70), 0), 0x200, 160, 112);
        return (p.X, p.Y);
    }

    /// <summary>
    /// A quad packet built at its place, re-projected as RotTransPers4 projects its four vertices into it (801ce198): the
    /// corner words of a POLY_F4 / FT4 / G4 / GT4 (and a poly-line's vertices); draw-mode packets pass unchanged.
    /// </summary>
    public MenuPacket Project(MenuPacket packet)
    {
        int[] corners = packet.Code switch
        {
            >= 0x28 and <= 0x2b => [1, 2, 3, 4],
            >= 0x2c and <= 0x2f => [1, 3, 5, 7],
            >= 0x38 and <= 0x3b => [1, 3, 5, 7],
            >= 0x3c and <= 0x3f => [1, 4, 7, 10],
            // A flat poly-line (801cfb48's outlines, RotTransPers3): every vertex up to the terminator.
            >= 0x48 and <= 0x4b => [.. System.Linq.Enumerable.Range(1, packet.Words.Length - 2)],
            _ => [],
        };
        if (corners.Length == 0) return packet;
        var words = (uint[])packet.Words.Clone();
        foreach (int i in corners)
        {
            var (x, y) = Point((short)(words[i] & 0xffff), (short)(words[i] >> 16));
            words[i] = PsxMath.PackPoint(x, y);
        }
        return new MenuPacket(words);
    }

    /// <summary>An element's packets through the matrix.</summary>
    public Action<MenuPacket> Through(Action<MenuPacket> add) => packet => add(Project(packet));
}
