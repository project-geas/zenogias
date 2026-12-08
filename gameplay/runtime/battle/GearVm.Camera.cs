// SPDX-License-Identifier: AGPL-3.0-only
namespace Xeno.Battle;

/// <summary>The Gear handlers that drive the battle camera's tracks (battle overlay 800ad724..800adcf0, 800ab58c); the
/// state is the one camera's (<see cref="BattleCamera"/>, through <see cref="IGearHost.Camera"/>), the records come from
/// the interpreter's track pool (800c3d0c, the frame's sp+130).</summary>
public sealed partial class GearVm
{
    partial void RegisterCamera()
    {
        // 0f 800ab58c: camera mode 1 unless locked (800bcad0), the camera tracks released (800b00f4), 800c3df8 = 0.
        Set(0x0f, (_, _) => Host.Camera.EndTracks(TrackPool));
        // 65 / 66 800ad724: the target (65, track 7, starting at the drawn target 800d335c) or the eye (66, track 8, from
        // the drawn eye 800d3354) moves towards a goal: word 1 = selector << 8 | id, word 2 = updates << 8 | arena entry,
        // word 3 a height. Selector f6: the Gear's goal (+88..+8c) raised by the height; f5 / f4: arena point +47c / +482 of
        // the entry; else the selected Gear (800af438) with the height in its own height's units (800aa600; 1/64 without a
        // Gear) and, for f9, halfway to the first target (800c3e30). Kind = argument (+2 for a literal goal).
        Set(0x65, CameraPoint);
        Set(0x66, CameraPoint);
        // 67 800ad990: parameter track (word 1 = track << 8 | id; word 2 = updates << 8 | flags) from a start (word 3) to an
        // end (word 4). Yaws (0, 1) are relative to the Gear's heading (root +56) unless argument bit 20h, the pitch (2) is
        // 12 bits; distances and lifts (3..6) are scaled by the arena's s16 +344. Flag 20h: the start is relative to the
        // parameter's value; 40h: the end is relative to the start (to the parameter's value with 20h); else an angle ends at the start plus the shorter turn
        // to the end. Kind = (argument &amp; 1fh) + 2.
        Set(0x67, (c, f) =>
        {
            var camera = Host.Camera;
            int word = f.U16(), track = word >> 8, id = word & 0xff;
            word = f.U16(); int updates = word >> 8, flags = word & 0xff;
            int value = f.U16(), end = f.U16();
            int heading = (f.Argument & 0x20) != 0 ? 0 : c.Skeleton.U16(0, GearSkeleton.Rotation + 2);
            int current;
            if (track < 3) current = camera.TrackValues[track] & 0xfff;
            else if (track < 7)
            {
                current = (ushort)camera.TrackValues[track];
                int scale = (short)Host.ArenaWord(0x344);
                value = (int)((uint)((short)value * scale) >> 12); end = (short)end * scale >> 12;
            }
            else throw new GearProgramException($"Gear {c.Name} 67 at 0x{f.Start:x}: camera parameter track {track} (800ad990 reads an unset value for tracks past 6).");
            int start;
            if ((flags & 0x20) != 0) start = current + value;
            else if (track < 2) start = (value + heading) & 0xfff;
            else if (track < 3) start = value & 0xfff;
            else start = value;
            // 800adae8: with 20h the start is stored but t0 keeps the parameter's value, so 40h adds the end to that.
            int goal;
            if ((flags & 0x40) != 0) goal = ((flags & 0x20) != 0 ? current : start & 0xffff) + (end & 0xffff);
            else if (track < 3)
            {
                int from = track < 2 ? (value + heading) & 0xfff : value & 0xfff;
                int turn = (end - value) & 0xfff;
                goal = (turn >= 0x800 ? turn | 0xf000 : turn) + from;
            }
            else goal = (short)end;
            camera.SetTrack(TrackPool, track, (f.Argument & 0x1f) + 2, id, start, 0, 0, goal, 0, 0, updates);
        });
        // 68 800adbf4: the tracks start (BattleCamera.StartTracks) with the yaws ratan2 of the drawn target - eye (x, z).
        // A Perfect Works build first skips the instruction while the enemy AI's 800c2048 is set, clearing it.
        Set(0x68, (_, _) =>
        {
            if (Host.TakeCameraSkip()) return;
            var camera = Host.Camera;
            int dx = camera.Target.X - camera.Eye.X, dz = camera.Target.Z - camera.Eye.Z;
            camera.StartTracks(TrackPool, Atan(dx, dz));
        });
        // 69 800adc9c: with no awaited id (ffh) the argument becomes it and the instruction waits; then it waits while a
        // track of that id ran in the last update (800c3b88 bit 0), and goes on with the id cleared.
        Set(0x69, (_, f) =>
        {
            var camera = Host.Camera;
            if (camera.TrackWait == 0xff) { camera.TrackWait = f.Argument; f.Wait(); return; }
            if ((camera.TrackState & 1) != 0) { f.Wait(); return; }
            camera.TrackWait = 0xff;
        });
        // 6a 800adcf0: the cut (800c3b8c = 1).
        Set(0x6a, (_, _) => Host.Camera.TrackCut = 1);
    }

    private void CameraPoint(GearController c, GearRunFrame f)
    {
        var camera = Host.Camera;
        int word = f.U16(), selector = word >> 8, id = word & 0xff;
        word = f.U16(); int updates = word >> 8, entry = word & 0xff;
        var start = f.Opcode == 0x65 ? camera.Target : camera.Eye;
        int slot = Select(c, selector) & 0xff;
        int height = f.U16();
        int kind = 2, x, y, z;
        switch (selector)
        {
            case 0xf6: x = c.U16(0x88); y = height + c.U16(0x8a); z = c.U16(0x8c); break;
            case 0xf5: case 0xf4:
            {
                int at = (selector == 0xf5 ? 0x47c : 0x482) + entry * 12;
                x = Host.ArenaWord(at); y = height + Host.ArenaWord(at + 2); z = Host.ArenaWord(at + 4); break;
            }
            default:
                kind = 0; x = slot; z = -1;
                if (Host.Gear(slot) is { } gear)
                {
                    int product = (short)height * gear.Height();
                    y = (product < 0 ? product + 0xfff : product) >> 12;
                    if (selector == 0xf9) { int targets = Host.Targets; z = 0; while (z < 13 && ((targets >> z) & 1) == 0) z++; }
                }
                else { int value = (short)height; y = (value < 0 ? value + 0x3f : value) >> 6; }
                break;
        }
        camera.SetTrack(TrackPool, f.Opcode - 0x5e, f.Argument + kind, id, start.X, start.Y, start.Z, x, y, z, updates);
    }
}
