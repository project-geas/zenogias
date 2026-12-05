// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno;

/// <summary>
/// Task slot 11 (init 80092234, update 800922ac): the screen centre y 8009be0c, which the map loop hands the GTE every pass
/// (SetGeomOffset(0xa0, [8009be0c]), 80071994..8007199c) and the particle draw projects with. The map's bss (8009bbb4..8009d80c,
/// cleared by the module runner 80019acc / 80019560) holds it, so it starts at 0. The init sets 0x8c for travel modes 1..5 and
/// 0x78 for 6..7 (with state 1, which the first update settles at 0x78); +0x50 keeps the centre in 20.12. The Yggdrasil task's
/// message 9 (8008ea68, the type-3 launch) lowers it one line a frame to 0x78 (state 1), message 0xa (8008ebe8, the landing)
/// raises it to 0x8c (state 2). Words: +0x20 state, +4 message, +0x50 the centre in 20.12; the runner status +0 (1 run the
/// update, 3 asleep: the update returns 3 in state 0, 80092324, and 80097770 wakes the slot with status 1). The battle's return
/// registers no resume for slot 11 (80072784..80072840): its words and 8009be0c (restored by 800758b4) stay as they were.
/// </summary>
public sealed class WorldMapScreenOffset
{
    /// <summary>8009be0c.</summary>
    public int CentreY { get; private set; }
    public int State { get; private set; }
    public int Message { get; private set; }
    /// <summary>+0x50: the centre in 20.12.</summary>
    public int Accumulated { get; private set; }
    /// <summary>The GTE offset y the draw task projects with this frame: the map loop sets it after the task runner
    /// (80071488 the runner, 8007199c SetGeomOffset), so the draw (slot 14) uses 8009be0c as the previous pass left it.</summary>
    public int ProjectedY { get; private set; }
    /// <summary>The runner status +0 the init or the last update returned (1 or 3), or 1 after a message woke it.</summary>
    public int Status { get; private set; }

    private static bool _verified;

    /// <summary>80092234 for travel mode 8009be10 <paramref name="travelMode"/>, over the centre <paramref name="centreY"/>
    /// 8009be0c held (the cleared bss: 0).</summary>
    public WorldMapScreenOffset(WorldMapProgram program, int travelMode, int centreY = 0)
    {
        Expect(program);
        CentreY = centreY;
        if (travelMode > 0)
        {
            if (travelMode < 6) CentreY = Low;
            else if (travelMode < 8) { CentreY = High; State = 1; }
        }
        Accumulated = CentreY << 12; Status = 1; ProjectedY = CentreY;
    }

    /// <summary>The two centres: 0x8c (80092258..80092264, 80092384..8009238c) and 0x78 (8009227c, 80092350..8009235c).</summary>
    public const int Low = 0x8c, High = 0x78;

    private static void Expect(WorldMapProgram program)
    {
        if (_verified) return;
        program.Expect("screen offset task",
            (0x8009223c, 0x8c42_be24), (0x80092244, 0x8c63_be10), (0x80092254, 0x2862_0006), (0x8009225c, 0x2402_008c), (0x80092264, 0xac22_be0c),
            (0x80092270, 0x2862_0008), (0x8009227c, 0x2402_0078), (0x80092288, 0x2402_0001), (0x8009228c, 0xa482_0020), (0x8009229c, 0x0002_1300),
            (0x800922a0, 0xac82_0050), (0x800922a8, 0x2402_0001), (0x800922c0, 0x2402_0009), (0x800922d4, 0x2402_000a), (0x800922dc, 0x2402_0002),
            (0x80092328, 0x2405_0003), (0x80092334, 0x2442_f000), (0x80092348, 0x2842_0078), (0x80092354, 0x3463_8000), (0x8009235c, 0x2402_0078),
            (0x80092368, 0x2442_1000), (0x8009237c, 0x2842_008c), (0x80092388, 0x3463_c000), (0x8009238c, 0x2402_008c), (0x8009239c, 0xa480_0020),
            (0x800923a4, 0x00a0_1021), (0x80071998, 0x8ca5_be0c), (0x8007199c, 0x0c01_284b));
        _verified = true;
    }

    /// <summary>80097770 to slot 11: taken only while none is pending; the slot runs its update again (status 1).</summary>
    public bool Send(int message) { if (Message != 0) return false; Status = 1; Message = message; return true; }

    /// <summary>800922ac, when the runner calls it (status 1).</summary>
    public void Frame()
    {
        ProjectedY = CentreY;
        if (Status != 1) return;
        if (Message == 9) { Message = 0; State = 1; }
        else if (Message == 0xa) { Message = 0; State = 2; }
        Status = 1;
        switch (State)
        {
            case 0: Status = 3; break;
            case 1:
                Accumulated -= 0x1000; CentreY = Accumulated >> 12;
                if (CentreY < High) { CentreY = High; Accumulated = 0x78000; State = 0; }
                break;
            case 2:
                Accumulated += 0x1000; CentreY = Accumulated >> 12;
                if (CentreY >= Low) { CentreY = Low; Accumulated = 0x8c000; State = 0; }
                break;
        }
    }
}
