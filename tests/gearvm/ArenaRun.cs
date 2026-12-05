// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Battle;
using Xeno.Disc;

namespace Xeno.Tests.GearVm;

/// <summary>`arena DISC ARENA FRAMES`: the arena's Gear controller (slot 1fh, <see cref="BattleGears.ArenaController"/>)
/// started on its animation 0 and run for FRAMES Gear frames (800aaa20 with one update); every MoveImage (1a) and screen
/// slot start (1b) is printed with its frame, for the per-frame comparison with retail (retail/retail_arena_frames.py).</summary>
internal static class ArenaRun
{
    private sealed class Host : DryRun.Host, IGearHost
    {
        public int Frame;
        public bool HasScreenSlots => true;
        public void MoveImage(int x, int y, int width, int height, int toX, int toY) => Console.WriteLine($"ARENA_MOVE frame={Frame} rect=({x},{y},{width},{height}) to=({toX},{toY})");
    }

    public static int Run(string image, int arena, int frames)
    {
        using var disc = XenoDisc.OpenImage(image);
        var model = ResourceContainer.Split(disc.DirectoryFile(BattleArenaSource.ArenaDirectory, 4 + arena * 2));
        var configuration = disc.DirectoryFile(BattleArenaSource.ArenaDirectory, 5 + arena * 2)[4..];
        var host = new Host();
        var vm = new Xeno.Battle.GearVm(host) { ConditionValue = Xeno.Battle.GearVm.Distance };
        var controller = BattleGears.ArenaController(model, configuration);
        vm.Start(controller, 0);
        Report(controller, 0);
        for (int frame = 1; frame <= frames; frame++) { host.Frame = frame; vm.Frame(controller, 1, 0); }
        Report(controller, frames);
        return 0;
    }

    private static void Report(GearController controller, int frame)
    {
        for (int slot = 0; slot < controller.ScreenSlots.Length; slot++)
        {
            var s = controller.ScreenSlots[slot];
            if (s.Active) Console.WriteLine($"ARENA_SLOT frame={frame} slot={slot} source={s.Source} mode={s.Mode} flags={s.Flags:x} curve={s.Curve} args={string.Join(',', s.Arguments)}");
        }
        Console.WriteLine($"ARENA_STATE frame={frame} cursor=0x{controller.Cursor:x} counter={controller.S16(0x40)}");
    }
}
