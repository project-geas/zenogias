// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;

namespace Xeno;

/// <summary>
/// The playable map's draw clock 8009c5bc and wave phase 8009c618, which the sea surface 80093a5c reads
/// (<see cref="WorldMapPackage.SurfaceHeight"/>). The set-up starts the terrain window on either path (8007250c 80097bc0 or
/// 80072548 80097cb8), which sets the clock to 0 and the phase to 0x400 (80097c44..80097c5c, 80097d30..80097d40); the draw
/// task (slot 14, update 80071a58) adds 0x40 to the clock every frame (80071b38..80071b4c), after the movers (slots 1..7), so
/// the n-th update of a mover reads n * 0x40.
/// </summary>
public sealed class WorldMapSurfaceClock
{
    public int Clock { get; private set; }
    public int Phase { get; }
    private readonly int _step;

    public WorldMapSurfaceClock(WorldMapProgram program)
    {
        program.Expect("map draw clock", Words);
        Phase = program.IsJapanese ? 1024 : (short)program.Code(0x80097d30);
        _step = program.IsJapanese ? 64 : (short)program.Code(0x80071b44);
    }

    /// <summary>The draw task's frame (80071b44).</summary>
    public void Advance() => Clock = unchecked(Clock + _step);
    /// <summary>The set-up's terrain window start (80097c54 / 80097d38).</summary>
    public void Reset() => Clock = 0;

    private static readonly (long, uint)[] Words =
    [
        (0x80097d30, 0x24020400), (0x80097d38, 0xac20c5bc), (0x80097d40, 0xac22c618), (0x80097c44, 0x24020400), (0x80097c54, 0xac20c5bc), (0x80097c5c, 0xac22c618),
        (0x80071b44, 0x24420040), (0x80071b4c, 0xac22c5bc), (0x8007250c, 0x0c025ef0), (0x80072548, 0x0c025f2e),
    ];
}
