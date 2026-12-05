// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using Xeno.Battling;

namespace Xeno;

/// <summary>One slot of the map program's task list ([8009be24]: 64 records of 0x80 bytes, 8009766c). The record is kept
/// in the retail layout: +0 state, +2 wait, +4 message, +0x18 init routine, +0x1c update routine, +0x20 phase, +0x22 frame
/// count; the rest belongs to the task.</summary>
public sealed class WorldMapTaskSlot
{
    public readonly byte[] Record = new byte[0x80];
    public IWorldMapTask? Task;
    public int Word(int offset) => XenoBinary.S32(Record, offset);
    public void Word(int offset, int value) => XenoBinary.Set32(Record, offset, value);
    public short Half(int offset) => XenoBinary.S16(Record, offset);
    public void Half(int offset, int value) => XenoBinary.Set16(Record, offset, value);
    public short State { get => Half(0); set => Half(0, value); }
    public short Wait { get => Half(2); set => Half(2, value); }
    public short Message { get => Half(4); set => Half(4, value); }
    public uint Init { get => (uint)Word(0x18); set => Word(0x18, unchecked((int)value)); }
    public uint Update { get => (uint)Word(0x1c); set => Word(0x1c, unchecked((int)value)); }
    public short Phase { get => Half(0x20); set => Half(0x20, value); }
    public short Frames { get => Half(0x22); set => Half(0x22, value); }
}

/// <summary>One landmark instance as the map's tasks move it: its rotation (+0x20), its place (+8: x, y, z in map units) and
/// the instance it hangs from (+0x50, -1 for none; the draw 800848f4 composes the two).</summary>
public sealed class WorldMapLandmarkInstance
{
    public BattlingMatrix Rotation;
    public int X, Y, Z;
    public int Parent = -1;
    /// <summary>+0 (the draw skips a set instance), +2 the model, +4 the flags, +0x18..+0x1c the placement's angles.</summary>
    public int Hidden, Model, Flags;
    public short RotationX, RotationY, RotationZ;
    /// <summary>Whether a task has written the instance (its place or rotation): the presentation leaves the others where the
    /// package placed them.</summary>
    public bool Moved, Turned;
    /// <summary>What the draw-only writers left in the model's packets (+0x48 / +0x4c).</summary>
    public readonly WorldMapInstancePackets Packets = new();

    /// <summary>80084580 (every set-up, the playable map's and the cutscenes', calls it): one instance per placement of the
    /// record (+2 model, +4 flags, +8 x, +0xc y, +0x10 the negated z, 800846bc..800846c8; +0x18..+0x1c the angles and +0x20
    /// their RotMatrixYXZ 8004a92c; +0x50 no parent), then the instance 800847f4 names hidden.</summary>
    public static WorldMapLandmarkInstance[] Place(WorldMapPackage package)
    {
        var program = package.Program; program.ExpectInstanceInit();
        var placements = package.Placements; var instances = new WorldMapLandmarkInstance[placements.Length];
        for (int index = 0; index < placements.Length; index++)
        {
            var p = placements[index];
            var instance = instances[index] = new() { Model = p.Model, Flags = p.Flags, X = p.X, Y = p.Y, Z = -p.Z, RotationX = (short)p.RotationX, RotationY = (short)p.RotationY, RotationZ = (short)p.RotationZ };
            BattlingMath.RotMatrixYXZ(instance.RotationX, instance.RotationY, instance.RotationZ, ref instance.Rotation);
        }
        if (program.HiddenPlacement < instances.Length) instances[program.HiddenPlacement].Hidden = 1;
        return instances;
    }
}

/// <summary>A call a cutscene routine makes into the sound unit or the effect emitter, with its arguments.</summary>
public sealed record WorldMapCutsceneCall(uint Routine, int[] Arguments);

/// <summary>A task routine pair of the map program, reimplemented once: its init and update return the slot's next state.</summary>
public interface IWorldMapTask
{
    short Init(WorldMapCutscene map, WorldMapTaskSlot slot);
    short Update(WorldMapCutscene map, WorldMapTaskSlot slot);
}

/// <summary>Where a cutscene mode returns: its free routine writes the resume words +0x231a field, +0x231c heading,
/// +0x2320 entry and sets 8009bbc4, which makes the exit (80071118..80071124) keep them.</summary>
public readonly record struct WorldMapCutsceneExit(int Field, int Heading, int Entry, bool Keep);

/// <summary>
/// The world map's cutscene modes 8..18 as the program runs them (mode table 0x8009a058 {init, set-up, free}). Every mode
/// shares the init 80071ef0 (the loader of its map record's files, <see cref="WorldMapProgram.MapRecord"/>) and the frame
/// loop 800712d0, which starts with 8009d554 = 1 (800712f0..80071308), runs the task list 80097800 every frame and ends the
/// mode when 8009d554 is 0 (800719bc); the set-up routine places the focus, sets the fader and camera words and registers the
/// mode's tasks; the free routine names the field to return to. Each set-up, free and task routine is implemented once here
/// and serves every mode whose table names it (8 and 11 share 80077214 / 80077480). The program's shared words keep their
/// retail units: angles 4096 to the turn, places in 20.12 map units.
/// </summary>
public sealed class WorldMapCutscene
{
    public const int Slots = 64;
    public WorldMapProgram Program { get; }
    public int Mode { get; }
    public (uint Init, uint Update, uint Free) Routines { get; }
    public readonly WorldMapTaskSlot[] Tasks = new WorldMapTaskSlot[Slots];
    /// <summary>8009bd38: camera pitch, yaw and roll.</summary>
    public short Pitch, Yaw, Roll;
    /// <summary>8009bd40: the camera record 80096f18 fills: eye x,y,z,pad then the point looked at x,y,z,pad (x and z
    /// relative to the camera target 8009be28, y absolute); 8009bd50: the up vector.</summary>
    public readonly short[] Camera = new short[8];
    public readonly int[] Up = new int[3];
    /// <summary>8009c5ac: the focus the set-up places (the party's place on the playable map) and its fourth word 8009c5b8;
    /// 8009be28: the camera target, four words.</summary>
    public readonly int[] Focus = new int[4], Target = new int[4];
    /// <summary>8009d55c: the place the camera follows (x, y, z in 20.12; the party's place on the playable map); cutscene
    /// tasks hand their place to it.</summary>
    public readonly int[] Position = new int[3];
    /// <summary>8009c808: the view matrix the terrain draw builds from the camera record (form 1, 80097244) or the angles
    /// (form 0, 80097440).</summary>
    public BattlingMatrix View;
    /// <summary>8009bbb4: the centre of the terrain window (x, y, z in 20.12): 800980d4 keeps it within 0x800000 of the
    /// loaded chunks and asks for the chunks ahead (8009d558); 80097bc0 starts it at the focus.</summary>
    public readonly int[] Window = new int[3];
    /// <summary>8009d160 and 8009d2b4: the map record's chunks in x and z (80071b9c), the wrap of a place (80093354).</summary>
    public int ChunksX, ChunksZ;
    /// <summary>[8009c620]: the map's landmark instances (0x54 bytes each, 800847a8); the tasks that move them are typed here
    /// and the draw (800848f4) composes each with the instance it hangs from.</summary>
    public WorldMapLandmarkInstance[] Instances { get; private set; } = [];
    /// <summary>The map record's package (its placements give the landmark instances).</summary>
    public WorldMapPackage Package { get; }
    /// <summary>The calls the routines made this frame that reach the sound unit or start an effect (recorded in order for
    /// the presentation); <see cref="SetUpCalls"/> holds the set-up's.</summary>
    public readonly List<WorldMapCutsceneCall> Calls = new(), SetUpCalls = new();
    /// <summary>The map file (b+n) the set-up loads as its sound-effect set (800721e4), or -1.</summary>
    public int SoundSetFile { get; internal set; } = -1;
    /// <summary>Whether the set-up registered that set (80038428): the sound calls address its identifier.</summary>
    public bool SoundSetRegistered => SetUpCalls.Exists(call => call.Routine == WorldMapCutsceneRoutines.SoundSetRegister);
    /// <summary>8009d3f0 camera distance (20.12), 8009d3cc fader step, 8009cca4 fader blend (draw mode abr), 8009c178 fading,
    /// 8009cd40 the frame hook, 8009c5bc the draw clock, 8009d554 loop enabled, 8009d7cc exit code, 8009be0c the screen
    /// centre y (SetGeomOffset 0xa0, y), 8009d144 the terrain draw form, 8009d804 the leave countdown.</summary>
    /// <summary>Whether the running draw task draws the terrain (800983a0 / 8009932c) and the draw clock 8009c5bc it read.</summary>
    public bool TerrainDrawn; public int TerrainClock;
    public int Distance, FadeStep, FadeBlend, Fading, Hook, Clock, Enabled, ExitCode, CentreY, DrawForm, Leaving;
    /// <summary>8009d3d4: the arrival's position word (+0x231e of the campaign block, stored by the entry 80070fd8): set-ups,
    /// tasks and free routines index their tables by it.</summary>
    public int Arrival { get; init; }
    /// <summary>8009c618: the wave phase the sea surface (80093a5c) adds to each row's angle (the terrain window's start sets it).</summary>
    public int WavePhase;
    /// <summary>The set-up's music: the bank file (b+4, 80037fd8) and the music file (b+5, 80039850/80039a80) with its
    /// volume; -1 when the set-up plays none (the field's music keeps playing).</summary>
    public int MusicBankFile { get; internal set; } = -1;
    public int MusicFile { get; internal set; } = -1;
    public int MusicVolume { get; internal set; }
    internal bool MusicOpened, MusicFilesLoaded;
    /// <summary>The place a map script's opcode 4 keeps in the scratch pad (1f8000a0) for opcode 5's emitter.</summary>
    internal (short X, short Y, short Z) ScriptPlace;
    /// <summary>The kernel generator 8003fa38 the routines draw from: the campaign's one generator (XenoWorld.NextRandom on the
    /// seed word 8005a1fc). The presentation binds it before the first frame.</summary>
    public Func<int>? Random { get; set; }
    /// <summary>One draw of 8003fa38 (0..0x7fff).</summary>
    public int NextRandom() => (Random ?? throw new InvalidOperationException($"Cutscene mode {Mode} draws the kernel random (8003fa38) without the campaign's generator."))();
    /// <summary>8009cd4c and 8009bd10: the pad's held and pressed words this frame (800712d0 copies them from the kernel).</summary>
    public int Held, Pressed;
    public int Frame { get; private set; }
    /// <summary>8009d7f0: the draw buffer the frame builds (0 or 1; the frame loop flips it before the tasks, 800712d0 starts it
    /// at 1). The colour writers address the packets of this buffer (instance +0x48 + buffer * 4).</summary>
    public int DrawBuffer { get; private set; } = 1;

    private WorldMapCutscene(WorldMapProgram program, int mode, WorldMapPackage package)
    {
        Program = program; Mode = mode; Routines = program.Modes[mode]; Package = package;
        if (package.Program != program || package.Configuration != program.MapRecord(mode, 0)) throw new ArgumentException($"Cutscene mode {mode} loads map record {program.MapRecord(mode, 0)}, not {package.Configuration}.", nameof(package));
        for (int slot = 0; slot < Slots; slot++) Tasks[slot] = new();
        var record = program.MapRecords[program.MapRecord(mode, 0)];
        ExitCode = record.ExitMode;                                                                  // 80071ccc: the record's exit code
        Trees = new WorldMapTrees(package);
        ChunksX = record.ChunksX; ChunksZ = record.ChunksZ;                                          // 80071cb4..80071cbc
    }

    /// <summary>Runs the mode's set-up routine (the mode table's second word) and starts the frame loop.</summary>
    public static WorldMapCutscene Start(WorldMapProgram program, int mode, WorldMapPackage package, int arrival = 0)
    {
        mode &= 0x7fff;
        if (mode < 8 || mode >= program.Modes.Length) throw new ArgumentOutOfRangeException(nameof(mode), mode, "The cutscene modes are 8..18 (0x8009a058).");
        var map = new WorldMapCutscene(program, mode, package) { Arrival = arrival };
        WorldMapCutsceneRoutines.SetUp(map);
        map.Enabled = 1;                                                                            // 800712f0..80071308
        return map;
    }

    /// <summary>80097718: the first slot without an update routine takes the pair; +0, +2, +4, +0x20 and +0x22 are cleared.</summary>
    public void Register(uint init, uint update)
    {
        foreach (var slot in Tasks)
        {
            if (slot.Update != 0) continue;
            slot.State = 0; slot.Wait = 0; slot.Message = 0; slot.Init = init; slot.Update = update; slot.Phase = 0; slot.Frames = 0;
            slot.Task = WorldMapCutsceneRoutines.Task(init, update);
            return;
        }
    }

    /// <summary>One frame of the loop: the pad words, then the task runner 80097800 over every slot with an update routine
    /// (jump table 80070ce8 on the state: 0 init, 1 update, 2 wait +2 frames then update, 3 done, 4 free +0x4c).</summary>
    public void Advance(int held, int pressed)
    {
        if (Enabled == 0) throw new InvalidOperationException("The cutscene's loop has ended (8009d554 = 0).");
        Held = held & 0xffff; Pressed = pressed & 0xffff; Calls.Clear();
        DrawBuffer ^= 1;                                                                            // 80071430..80071464
        foreach (var slot in Tasks)
        {
            if (slot.Update == 0) continue;
            switch (slot.State)
            {
                case 0: slot.State = slot.Task!.Init(this, slot); break;
                case 1: slot.State = slot.Task!.Update(this, slot); break;
                case 2: slot.Wait--; if (slot.Wait <= 0) slot.State = 1; break;
            }
        }
        Frame++;
    }

    /// <summary>The loop has ended (8009d554 = 0, 800719bc); <see cref="ExitCode"/> 0 returns to a field (80071108).</summary>
    public bool Ended => Enabled == 0;

    /// <summary>The mode's free routine (the mode table's third word) after the loop: where the party returns.</summary>
    public WorldMapCutsceneExit Leave() => Ended ? WorldMapCutsceneRoutines.Free(this) : throw new InvalidOperationException("The cutscene's loop is still running.");

    /// <summary>The fader's drawn level this frame (0 clear .. 0xff full) and its blend: the tile 800923a8 draws with draw-mode
    /// abr 8009cca4 (1 adds white, 2 subtracts).</summary>
    public int FadeLevel { get; internal set; }

    /// <summary>80096f18: the camera record for the target and distance at the angles: eye = target + RotMatrixYXZ(pitch, yaw,
    /// 0) applied to (0, 0, -distance) (8004a92c, ApplyMatrixLV 8004947c), x and z kept relative to the target; the point
    /// looked at is (0, target y, 0); up = RotMatrixYXZ(0, yaw, roll) applied to (0, -0x1000, 0) (80049cec).</summary>
    public void Look() => Look(Camera, Up, Target[1], Distance, Pitch, Yaw, Roll);

    /// <summary>80096f18 over any record (the one implementation, shared with the playable map's camera
    /// <see cref="WorldMapCamera"/>): <paramref name="camera"/> eye and point, <paramref name="up"/> the up vector, the target's
    /// y (20.12), the distance (20.12) and the angles.</summary>
    public static void Look(short[] camera, int[] up, int targetY, int distance, short pitch, short yaw, short roll)
    {
        camera[4] = 0; camera[6] = 0; camera[5] = (short)(targetY >> 12);
        var matrix = new BattlingMatrix(); BattlingMath.RotMatrixYXZ(pitch, yaw, 0, ref matrix);
        var forward = new BattlingVector { X = 0, Y = 0, Z = -(distance >> 12) };
        BattlingMath.Apply(matrix, forward, out var eye);
        camera[0] = (short)eye.X; camera[1] = (short)(camera[5] + eye.Y); camera[2] = (short)eye.Z;
        var turn = new BattlingMatrix(); BattlingMath.RotMatrixYXZ(0, yaw, roll, ref turn);
        var vector = BattlingMath.ApplyShort(turn, 0, -0x1000, 0, false);
        up[0] = vector.X; up[1] = vector.Y; up[2] = vector.Z;
    }

    /// <summary>80097770: a message to a task slot; taken only when the slot has none (+4 is 0): the slot runs again (+0 = 1)
    /// with the message. Returns whether it was taken.</summary>
    public bool Message(int slot, int message)
    {
        var task = Tasks[slot];
        if (task.Message != 0) return false;
        task.State = 1; task.Message = (short)message; return true;
    }

    /// <summary>A recorded sound or effect call (routine and its arguments).</summary>
    internal void Call(uint routine, params int[] arguments) { Calls.Add(new(routine, arguments)); WorldMapCutsceneRoutines.Emitters(this, routine, arguments); }
    /// <summary>The map's effect emitters and particles ([8009bcc0] / [8009bdf4]), set up by the set-up's 80088f64.</summary>
    public WorldMapEffects? Effects { get; internal set; }

    /// <summary>The base matrix 8009a180 (identity in the installed program) the angle routine 80097070 starts from.</summary>
    public BattlingMatrix BaseMatrix() => Program.BaseMatrixValue();

    /// <summary>80097244 (the terrain draw's form 1): the view matrix 8009c808 looking from the camera record's eye at its
    /// second point. The direction (point - eye) is normalised (VectorNormal 80048d7c), crossed with the up vector 8009bd50
    /// (OuterProduct12 8004a480) and normalised, crossed again and normalised; the rows are the side, the up and the
    /// direction; the translation is the rotation applied to the negated eye (ApplyMatrixSV 80049cec, TransMatrix
    /// 80049d9c).</summary>
    public void LookAt()
    {
        var forward = new BattlingVector(Camera[4] - Camera[0], Camera[5] - Camera[1], Camera[6] - Camera[2]);
        BattlingMath.Normalize(forward.X, forward.Y, forward.Z, out var n3);
        var direction = new BattlingVector(n3.X, n3.Y, n3.Z);
        var side = BattlingMath.OuterProduct12(direction, new BattlingVector(Up[0], Up[1], Up[2]));
        BattlingMath.Normalize(side.X, side.Y, side.Z, out var n1);
        var top = BattlingMath.OuterProduct12(direction, new BattlingVector(n1.X, n1.Y, n1.Z));
        BattlingMath.Normalize(top.X, top.Y, top.Z, out var n2);
        View.M00 = n1.X; View.M01 = n1.Y; View.M02 = n1.Z; View.M10 = n2.X; View.M11 = n2.Y; View.M12 = n2.Z; View.M20 = n3.X; View.M21 = n3.Y; View.M22 = n3.Z;
        var moved = BattlingMath.ApplyShort(View, -Camera[0], -Camera[1], -Camera[2], false);
        View.Tx = moved.X; View.Ty = moved.Y; View.Tz = moved.Z;
    }

    /// <summary>80097440 (the terrain draw's form 0): the view matrix 8009c808 from the angles 8009bd38: three copies of the
    /// base matrix 8009a180 turned by RotMatrixX(-pitch) 8004ae4c, RotMatrixY(-yaw) 8004afec and RotMatrixZ(-roll) 8004b18c;
    /// view = Z . (X . Y) (MulMatrix0 8004920c twice); the translation is the view applied to the negated eye of the camera
    /// record 8009bd40 (kept in the scratch pad at 1f8000a0, ApplyMatrixSV 80049cec, TransMatrix 80049d9c). The negated eye
    /// stays in the scratch pad, where the map scripts keep their place (<see cref="ScriptPlace"/>).</summary>
    public void ViewFromAngles()
    {
        View = ViewFromAngles(Program, Camera, Pitch, Yaw, Roll);
        ScriptPlace = (unchecked((short)-Camera[0]), unchecked((short)-Camera[1]), unchecked((short)-Camera[2]));
    }

    /// <summary>80097440 over any camera record and angles (the one implementation, shared with <see cref="WorldMapCamera"/>).</summary>
    public static BattlingMatrix ViewFromAngles(WorldMapProgram program, short[] camera, short pitch, short yaw, short roll)
    {
        BattlingMatrix x = program.BaseMatrixValue(), y = program.BaseMatrixValue(), z = program.BaseMatrixValue(), xy = default, view = default;
        BattlingMath.RotMatrixX(-pitch, ref x); BattlingMath.RotMatrixY(-yaw, ref y); BattlingMath.RotMatrixZ(-roll, ref z);
        BattlingMath.MulMatrix0(x, y, ref xy);
        BattlingMath.MulMatrix0(z, xy, ref view);
        var moved = BattlingMath.ApplyShort(view, unchecked((short)-camera[0]), unchecked((short)-camera[1]), unchecked((short)-camera[2]), false);
        view.Tx = moved.X; view.Ty = moved.Y; view.Tz = moved.Z; return view;
    }

    /// <summary>The packets the particles' draw 80089c78 linked this frame (<see cref="WorldMapParticleDraw"/>), in particle
    /// order.</summary>
    public readonly List<WorldMapParticlePacket> Packets = new();
    /// <summary>Whether the set-up called 800863e0; the clouds themselves start when the map runs (<see cref="StartClouds"/>).</summary>
    public bool CloudsRequested { get; internal set; }
    /// <summary>Whether the set-up built the minimap's packets (80073e30): only then does the draw task's 800740b8 show one.</summary>
    public bool MinimapBuilt { get; internal set; }
    /// <summary>80073e30, the minimap's packet build.</summary>
    public const uint MinimapBuild = 0x80073e30;
    public WorldMapClouds? Clouds { get; private set; }
    /// <summary>The cloud quads the draw task linked this frame, in the GPU's order.</summary>
    public readonly List<WorldMapQuad> CloudQuads = new();
    /// <summary>800863e0 as the set-up ran it, from the generator <paramref name="random"/>.</summary>
    public void StartClouds(Func<int> random) { if (CloudsRequested) Clouds = WorldMapClouds.Start(Program, random); }
    /// <summary>The record's trees (8008615c) and the packets the draw task linked this frame, in link order.</summary>
    public WorldMapTrees? Trees { get; private set; }
    public readonly List<WorldMapQuad> TreeQuads = new();
    /// <summary>Whether this frame's draw task linked the sky (80073b04 and 800737ec, <see cref="WorldMapSky"/>).</summary>
    public bool SkyDrawn { get; internal set; }

    /// <summary>80097070: the camera angles 8009bd38 read back from the view matrix (skipped while its row 2 x and z are
    /// both 0): yaw = ratan2(m20, m22) &amp; 0xfff; the view times the base turned by the yaw (RotMatrixY 8004afec,
    /// MulMatrix0 8004920c) gives pitch = ratan2(m12, m11); that times the base turned by the pitch (RotMatrixX 8004ae4c)
    /// gives roll = -ratan2(m10, m11).</summary>
    public void Angles()
    {
        if (AnglesOf(View, out var pitch, out var yaw, out var roll)) { Pitch = pitch; Yaw = yaw; Roll = roll; }
    }

    /// <summary>80097070 over any matrix (a0) into any angle triple (a1): false when its row 2 x and z are both 0 (the
    /// routine then leaves the angles as they were).</summary>
    public bool AnglesOf(in BattlingMatrix matrix, out short pitch, out short yaw, out short roll) => Program.AnglesOf(matrix, out pitch, out yaw, out roll);

    /// <summary>80084580 (every set-up calls it): one landmark instance per placement of the record (+2 model, +4 flags, +8 x,
    /// +0xc y, +0x10 the negated z, 800846bc..800846c8; +0x18..+0x1c the angles and +0x20 their RotMatrixYXZ 8004a92c; +0x50
    /// no parent), then the instance 800847f4 names hidden.</summary>
    public void PlaceInstances()
    {
        Instances = WorldMapLandmarkInstance.Place(Package);
    }

    /// <summary>80093354: a place's x and z kept inside the map (the record's chunks shifted left by 23).</summary>
    public void Wrap(WorldMapTaskSlot slot, int offset)
    {
        int x = slot.Word(offset), z = slot.Word(offset + 8);
        WorldMapMover.Wrap(ref x, ref z, Package); slot.Word(offset, x); slot.Word(offset + 8, z);
    }

    /// <summary>The eight-byte swap the view task makes after 80096f18 (8007764c..800776c4): the eye and the point looked at
    /// change places, so the camera stands at the target and looks out.</summary>
    public void SwapEye()
    {
        for (int index = 0; index < 4; index++) (Camera[index], Camera[index + 4]) = (Camera[index + 4], Camera[index]);
    }
}

/// <summary>The cutscene routines of the map program, each reimplemented once. Constants are read from the installed
/// program's own instruction words (each read checks the opcode at its address); a routine not reimplemented is refused with
/// its address.</summary>
public static partial class WorldMapCutsceneRoutines
{
    public const uint RegisterRoutine = 0x80097718;

    /// <summary>The task routine pairs reimplemented here.</summary>
    public static IWorldMapTask Task(uint init, uint update) => (init, update) switch
    {
        (0x800923a8, 0x800925a0) => Fader.Instance,
        (0x8007756c, 0x800776e0) => View.Instance,
        (0x80087710, 0x80087734) => Turn.Instance,
        (0x80071a50, 0x80071a58) => Draw.Map,
        (0x80078948, 0x80078950) => Draw.Flight,
        (0x80077dc8, 0x80077e68) => Path.Instance,
        (0x8007828c, 0x800783e8) => Flight.Instance,
        (0x80078e2c, 0x80078ea4) => ShakingCamera.Instance,
        (0x800795e4, 0x80079778) => Descent.Instance,
        (0x8007a144, 0x8007a1b4) => Wake.Instance,
        (0x8007a410, 0x8007a430) => Trail.Instance,
        (0x8007a568, 0x8007a570) => Splash.Instance,
        (0x800794d8, 0x80079538) => Waves.Instance,
        (0x8007de14, 0x8007de98) => ScriptDirector.Instance,
        (0x8007e450, 0x8007e4e4) => ApproachCamera.Instance,
        (0x8007eca4, 0x8007ee34) => Lander.Instance,
        (0x8007f8ac, 0x8007f968) => Beam.Instance,
        (0x8007fc8c, 0x8007fd30) => Glow.Instance,
        (0x80081174, 0x800811c0) => SequenceDirector.Instance,
        (0x800813e8, 0x80081470) => StormCamera.Instance,
        (0x800817a0, 0x80081868) => ColourRamp.Instance,
        (0x800819c8, 0x80081b24) => TowerRamp.Instance,
        (0x80081c3c, 0x80081d80) => Rain.Instance,
        (0x80081fb4, 0x80081fd8) => RainControl.Instance,
        (0x8007c36c, 0x8007c3b8) => Director.Instance,
        (0x8007c724, 0x8007c7d8) => FollowingCamera.Instance,
        (0x8007cc6c, 0x8007cd20) => LeadShip.Instance,
        (0x8007ce84, 0x8007cf18) => WaveShip.Escort,
        (0x8007d078, 0x8007d110) => WaveShip.Sinking1,
        (0x8007d228, 0x8007d2b8) => WaveShip.Sinking2,
        (0x8007d414, 0x8007d4a4) => WaveShip.Sinking3,
        (0x8007d600, 0x8007d690) => WaveShip.Steady,
        (0x8007d774, 0x8007d7fc) => RisingShip.Instance,
        (0x8007a9b4, 0x8007a9f8) => QuakeDirector.Instance,
        (0x8007ad34, 0x8007add4) => QuakeCamera.Instance,
        (0x8007b200, 0x8007b394) => Rings.First,
        (0x8007b604, 0x8007b798) => Rings.Second,
        (0x8007ba08, 0x8007ba10) => Stream.Instance,
        (0x8007bb60, 0x8007bbec) => TrackFlight.Instance,
        (0x80076a14, 0x80076a1c) => Draw.Scripted,
        (_, ScriptUpdate) => Script.Of(init),
        (0x8008032c, 0x80080370) => Sequencer.Instance,
        (0x80080578, 0x80080600) => RisingCamera.Instance,
        (0x80080900, 0x80080944) => Burst.Instance,
        (0x80080a28, 0x80080ac4) => Halo.Instance,
        (0x800827ec, 0x800828dc) => TourCamera.Instance,
        (0x80083214, 0x80083264) => Lights.Instance,
        (0x800834d0, 0x800834d8) => WindowRestart.Instance,
        (0x8008390c, 0x80083a00) => ColumnCamera.Instance,
        (0x80083fe4, 0x80084068) => Column.Instance,
        _ => throw new NotSupportedException($"World-map task {init:x8}/{update:x8} (registered by a cutscene set-up, 80097718) is not converted."),
    };

    /// <summary>The set-up routine the mode table names (the shared set-up, once for every mode): the routine's own
    /// constant stores (<see cref="Stores"/>) give the fader blend 8009cca4 and step 8009d3cc, the leave countdown 8009d804,
    /// the terrain draw form 8009d144, the frame hook 8009cd40 and the focus 8009c5ac..8009c5b4; its calls of 80097718 register
    /// the tasks in order. Every other call loads files, sound or effects. A store the shared set-up does not know is refused.</summary>
    public static void SetUp(WorldMapCutscene map)
    {
        var (stores, registrations, calls) = Routine(map.Program, map.Routines.Update, map.Arrival);
        int next = 0; bool musicCopied = false;
        void Through(int count) { for (; next < count; next++) Store(stores[next].Address, stores[next].Value); }
        foreach (var call in calls)
        {
            Through(call.StoresBefore);
            // 80097bc0 (every set-up calls it with the focus): the terrain window starts at the focus (x and z masked to
            // 0x7fffff, 80097c38..80097c94) and the draw clock 8009c5bc at 0.
            if (call.Target == WindowStart)
            {
                if (call.A0 is not int focus || (uint)focus != 0x8009c5ac) throw new NotSupportedException($"World-map cutscene set-up {map.Routines.Update:x8} starts the terrain window from {call.A0?.ToString("x8") ?? "a computed place"}, not the focus 8009c5ac.");
                StartWindow(map);
            }
            // 80072090: the record's files b+4 (music bank, into [8009c88c]), b+5 (music, [8009c884]), b+6 (the sound-effect
            // set, [8006259c]) and the others the draw reads, loaded in one call.
            else if (call.Target == RecordFilesLoad)
            {
                Expect(map.Program, "record files load", (0x80072094, 0x8c84cc98), (0x800720dc, 0xac22c88c), (0x800720d4, 0x8c84d3d0), (0x80072110, 0xac22c884), (0x80072108, 0x8c84d3c8), (0x80072144, 0xac22259c),
                    (0x80071c7c, 0x24420006), (0x80071c84, 0xac22d3c8));
                map.SoundSetFile = 6; map.MusicFilesLoaded = true;
            }
            // 80037fd8 on map file b+4 (the music bank, [8009c88c]): the bank's handle goes to 8006258c (as the playable
            // set-up's 800724d0..800724e0 does); 80039a80 plays the music b+5 the set-up opened (80039850) at volume a1.
            else if (call.Target == MusicBankLoad)
            {
                if (call.A0 != MusicBankFileValue || call.A1 is not int second || !map.MusicFilesLoaded) throw new NotSupportedException($"World-map cutscene set-up {map.Routines.Update:x8} loads a sound bank that is not the record's music bank.");
                Expect(map.Program, "music bank file", (0x80071c5c, 0x24420004), (0x80071c64, 0xac22cc98), (0x800720dc, 0xac22c88c));
                map.MusicBankFile = 4; map.SetUpCalls.Add(new(MusicBankLoad, [second]));
            }
            else if (call.Target == MusicPlay)
            {
                if (call.A1 is not int volume || call.A2 is not int third || !map.MusicOpened) throw new NotSupportedException($"World-map cutscene set-up {map.Routines.Update:x8} plays music it did not open.");
                Expect(map.Program, "music file", (0x80071c4c, 0x24630005), (0x80071c54, 0xac23d3d0), (0x80072110, 0xac22c884));
                map.MusicFile = 5; map.MusicVolume = volume; map.SetUpCalls.Add(new(MusicPlay, [volume, third]));
            }
            // 80089160 with no place (a1 = 0): an emitter group started where its own records say (mode 8's clouds, group 0xe).
            else if (call.Target == PlaceRoutine) map.PlaceInstances();
            // 800721e4: the record's sound-effect set, map file b+6 (80071c78..80071c84 keep b+6 at 8009d3c8), into [8006259c];
            // 80038428 with that pointer registers it (its identifier +0x14 addresses the set's sounds).
            else if (call.Target == SoundSetLoad)
            {
                Expect(map.Program, "sound set load", (0x800721e8, 0x8c84d3c8), (0x80071c7c, 0x24420006), (0x80071c84, 0xac22d3c8), (0x8007221c, 0xac25259c));
                map.SoundSetFile = 6; map.SetUpCalls.Add(new(SoundSetLoad, []));
            }
            else if (call.Target == SoundSetRegister)
            {
                if (call.A0 != SoundSetValue || map.SoundSetFile < 0) throw new NotSupportedException($"World-map cutscene set-up {map.Routines.Update:x8} registers a sound set that is not the record's.");
                map.SetUpCalls.Add(new(SoundSetRegister, []));
            }
            // 8003f968 copies the music b+5 ([8009c884]) to 80062648 before 80039850 opens it there (as 800725fc..8007260c).
            else if (call.Target == SequenceCopy)
            {
                if (call.A0 != SequenceCopyBuffer || call.A1 != MusicFileValue || !map.MusicFilesLoaded) throw new NotSupportedException($"World-map cutscene set-up {map.Routines.Update:x8} copies {call.A1?.ToString("x8") ?? "a computed buffer"} to {call.A0?.ToString("x8") ?? "a computed place"}, not the record's music.");
                musicCopied = true;
            }
            else if (call.Target == MusicOpen)
            {
                if (call.A0 != SequenceCopyBuffer || !musicCopied) throw new NotSupportedException($"World-map cutscene set-up {map.Routines.Update:x8} opens music that is not the record's b+5.");
            }
            else if (call.Target == EmitterStart)
            {
                if (call.A0 is not int group || call.A1 != 0 || call.A2 is not 0) throw new NotSupportedException($"World-map cutscene set-up {map.Routines.Update:x8} starts an emitter with computed arguments.");
                map.SetUpCalls.Add(new(EmitterStart, [group, 0, 0, 0, 0, 0])); Emitters(map, EmitterStart, [group, 0, 0, 0, 0, 0]);
            }
            // 80088f64: the emitter table's words cleared and the particles allocated.
            else if (call.Target == WorldMapEffects.Init) { map.Effects = WorldMapEffects.Load(map.Package); map.Effects.Initialise(); }
            // 800863e0: the clouds, drawn from the kernel generator; started with the campaign's generator when the map runs
            // (WorldMapTasks.StartCutscene: the routines draw from it).
            else if (call.Target == WorldMapClouds.InitAddress) map.CloudsRequested = true;
            // 80073e30: the minimap's packets built (the playable set-up's 80072464); without it 800740b8 links packets
            // nothing filled, so no minimap shows.
            else if (call.Target == WorldMapCutscene.MinimapBuild) map.MinimapBuilt = true;
            else if (SoundRoutines.Contains(call.Target)) throw new NotSupportedException($"World-map cutscene set-up {map.Routines.Update:x8} calls the sound routine {call.Target:x8}, which the shared set-up does not convert.");
        }
        Through(stores.Count);
        foreach (var (init, update) in registrations) map.Register(init, update);

        void Store(uint address, int? value)
        {
            int Known() => value ?? throw new InvalidDataException($"World-map cutscene set-up {map.Routines.Update:x8} stores an unknown value at {address:x8}.");
            switch (address)
            {
                case 0x8009cca4: map.FadeBlend = Known(); break;
                case 0x8009d3cc: map.FadeStep = Known(); break;
                case 0x8009d804: map.Leaving = Known(); break;
                case 0x8009d144: map.DrawForm = Known(); break;
                case 0x8009cd40: map.Hook = Known(); break;
                case >= 0x8009c5ac and <= 0x8009c5b4 when (address & 3) == 0: map.Focus[(address - 0x8009c5ac) / 4] = Known(); break;
                // 8006258c: the music bank's handle (80037fd8); 80062528: the opened music's handle (80039850).
                case 0x8006258c when value == MusicBankHandleValue: break;
                case 0x80062528 when value == MusicHandleValue: map.MusicOpened = true; break;
                // 80077284..800772d8: the base matrix 8009a180 copied to 8009be4c..8009be68 for the draw.
                case >= 0x8009be4c and <= 0x8009be68: break;
                default: throw new NotSupportedException($"World-map cutscene set-up {map.Routines.Update:x8} stores {value?.ToString("x") ?? "a computed value"} at {address:x8}, which the shared set-up does not convert.");
            }
        }
    }

    /// <summary>80097bc0: the terrain window starts at the focus (x and z masked to 0x7fffff, 80097c38..80097c94), the draw
    /// clock 8009c5bc at 0 and the wave phase 8009c618 (the sea surface 80093a5c reads it) at 0x400. Every set-up calls it,
    /// and 800834d8 calls it again on its message.</summary>
    public static void StartWindow(WorldMapCutscene map)
    {
        Expect(map.Program, "terrain window start", (0x80097c38, 0x3c04007f), (0x80097c3c, 0x3484ffff), (0x80097c4c, 0xac20bbb8), (0x80097c54, 0xac20c5bc), (0x80097c68, 0xac23bbb4), (0x80097c94, 0xac22bbbc));
        map.Window[0] = map.Focus[0] & 0x7fffff; map.Window[1] = 0; map.Window[2] = map.Focus[2] & 0x7fffff; map.Clock = 0;
        Expect(map.Program, "terrain window start wave phase", (0x80097c44, 0x24020400), (0x80097c5c, 0xac22c618));
        map.WavePhase = Signed(map.Program, 0x80097c44, 9);
        map.Trees?.Keep(map.Focus[0], map.Focus[2]);                                                // 80097c68..80097c94: 8009c838 / 8009c83c = 2
    }

    /// <summary>80037fd8 loads a sound bank (the record's music bank, map file b+4); 80039a80 plays opened music at a volume.</summary>
    public const uint MusicBankLoad = 0x80037fd8, MusicPlay = 0x80039a80;
    /// <summary>80072090 loads the record's files b+4, b+5, b+6, b+8 and the draw's into the kernel heap.</summary>
    public const uint RecordFilesLoad = 0x80072090;

    /// <summary>800721e4 loads the record's sound set; 80038428 registers a sound set (kernel).</summary>
    public const uint SoundSetLoad = 0x800721e4, SoundSetRegister = 0x80038428;
    /// <summary>8003f968: the kernel's memory copy (the set-ups copy the music b+5 before opening it).</summary>
    public const uint SequenceCopy = 0x8003f968;
    /// <summary>80062648: the buffer the music is copied to before 80039850 opens it.</summary>
    private const int SequenceCopyBuffer = unchecked((int)0x80062648);
    /// <summary>80084580: the landmark instances from the record's placements.</summary>
    public const uint PlaceRoutine = 0x80084580;
    /// <summary>80097bc0: the terrain window's start every set-up calls with the focus.</summary>
    public const uint WindowStart = 0x80097bc0;
    /// <summary>The kernel's sound routines the cutscene routines call: start (80039e60), volume (8003a2e4), fade (8003a3b8).</summary>
    public const uint SoundStart = 0x80039e60, SoundVolume = 0x8003a2e4, SoundFade = 0x8003a3b8;
    /// <summary>The effect emitter's start 80089160 (group, place, a2); recorded as group, whether a place is given, the place
    /// x, y, z and a2.</summary>
    public const uint EmitterStart = 0x80089160;
    private static readonly HashSet<uint> SoundRoutines = [SoundStart, SoundVolume, SoundFade];

    /// <summary>The field and entry the mode's free routine returns to, read before the mode runs (the presentation binds
    /// its field change ahead).</summary>
    public static (int Field, int Entry) Destination(WorldMapCutscene map) { var exit = Free(map); return (exit.Field, exit.Entry); }

    /// <summary>The free routine the mode table names (once for every mode): its stores to the resume words +0x231a (field),
    /// +0x2320 (entry), +0x231c (heading: the camera yaw 8009bd3a it loads) and 8009bbc4 (keep them). Every call frees
    /// memory or stops sound.</summary>
    public static WorldMapCutsceneExit Free(WorldMapCutscene map)
    {
        var (stores, _, _) = Routine(map.Program, map.Routines.Free, map.Arrival);
        int? field = null, entry = null, keep = null; bool heading = false;
        foreach (var (address, value) in stores)
        {
            switch (address)
            {
                case 0x8006f94e: field = value; break;
                case 0x8006f954: entry = value; break;
                case 0x8006f950: heading = value == YawValue; break;
                case 0x8009bbc4: keep = value; break;
                default: throw new NotSupportedException($"World-map cutscene free routine {map.Routines.Free:x8} stores at {address:x8}, which the shared free does not convert.");
            }
        }
        if (field is not int target || entry is not int at || keep is not int kept || !heading) throw new NotSupportedException($"World-map cutscene free routine {map.Routines.Free:x8} does not name a field, entry and the camera heading.");
        return new(target, map.Yaw & 0xffff, at, kept != 0);
    }

    /// <summary>A register holding the camera yaw halfword 8009bd3a (lhu at -0x42c6), as the free routines store it.</summary>
    private const int YawValue = int.MinValue;
    /// <summary>A register holding the sound set pointer [8006259c] (lw at 0x259c).</summary>
    private const int SoundSetValue = int.MinValue + 1;
    /// <summary>A register holding the music bank buffer [8009c88c] (map file b+4), the bank handle 80037fd8 returns, and the
    /// music handle 80039850 returns.</summary>
    private const int MusicBankFileValue = int.MinValue + 2, MusicBankHandleValue = int.MinValue + 3, MusicHandleValue = int.MinValue + 4;
    /// <summary>A register holding the music buffer [8009c884] (map file b+5).</summary>
    private const int MusicFileValue = int.MinValue + 5;
    private static bool Marker(int value) => value >= int.MinValue && value < int.MinValue + 16;

    /// <summary>
    /// Reads a set-up or free routine from its first word to its jr $ra in order (a call's delay slot first), tracking
    /// constant registers (lui, ori, addiu, addu/or with $zero) and the camera-yaw load, and returns each sw / sh to a known
    /// address (lui $at or a constant base register) with its value (null when computed) and each 80097718 call's a0/a1. A
    /// call leaves a0..a3, v0, v1 and t0..t9 unknown; branches are the routine's wait loops over its own calls.
    /// </summary>
    public static (List<(uint Address, int? Value)> Stores, List<(uint Init, uint Update)> Registrations) Stores(WorldMapProgram program, uint routine, int arrival = 0)
    {
        var (stores, registrations, _) = Routine(program, routine, arrival);
        return (stores, registrations);
    }

    /// <summary><see cref="Stores"/> with every call the routine makes: its target, a0, a1 and a2 when constant, and how many
    /// stores came before it.</summary>
    public static (List<(uint Address, int? Value)> Stores, List<(uint Init, uint Update)> Registrations, List<(uint Target, int? A0, int? A1, int? A2, int StoresBefore)> Calls) Routine(WorldMapProgram program, uint routine, int arrival)
    {
        var registers = new int?[32]; registers[0] = 0;
        var stores = new List<(uint Address, int? Value)>(); var registrations = new List<(uint, uint)>(); var calls = new List<(uint, int?, int?, int?, int)>();
        void Step(uint code)
        {
            uint op = code >> 26, rs = code >> 21 & 31, rt = code >> 16 & 31, rd = code >> 11 & 31; int immediate = (short)(code & 0xffff);
            switch (op)
            {
                case 0xf: registers[rt] = (int)((code & 0xffff) << 16); break;                                                 // lui
                case 9: registers[rt] = registers[rs] is int b ? b + immediate : null; break;                                  // addiu
                case 0xd: registers[rt] = registers[rs] is int o ? o | (int)(code & 0xffff) : null; break;                     // ori
                case 0x2b or 0x29 when rs == 29: break;                                                                        // the routine's own frame
                case 0x2b or 0x29:                                                                                              // sw, sh
                    if (registers[rs] is int @base) stores.Add(((uint)(@base + immediate), registers[rt] is int v && v != YawValue && op == 0x29 ? (short)v : registers[rt]));
                    else throw new InvalidDataException($"World-map routine {routine:x8} stores through an unknown base register.");
                    break;
                case 0x25 when registers[rs] is int y && (uint)(y + immediate) == 0x8009bd3a: registers[rt] = YawValue; break; // lhu of the yaw
                case 0 when (code & 0x3f) is 0x21 or 0x25: registers[rd] = registers[rs] is int a && registers[rt] is int c ? (rs == 0 ? c : rt == 0 ? a : (code & 0x3f) == 0x21 ? a + c : a | c) : null; break;
                case 0 when (code & 0x3f) is 0x00 or 0x02 or 0x03:                                                              // sll, srl, sra
                    if (rd != 0) registers[rd] = registers[rt] is int shifted && !Marker(shifted) ? (code & 0x3f) switch { 0 => shifted << (int)(code >> 6 & 31), 2 => (int)((uint)shifted >> (int)(code >> 6 & 31)), _ => shifted >> (int)(code >> 6 & 31) } : null;
                    break;
                case 0 when (code & 0x3f) is 0x08 or 0x0c: break;                                                               // jr
                case 4 or 5 or 6 or 7 or 1: break;                                                                             // branches
                case 0x23 when registers[rs] is int set && (uint)(set + immediate) == 0x8006259c: registers[rt] = SoundSetValue; break; // lw [8006259c]
                case 0x23 when registers[rs] is int bank && (uint)(bank + immediate) == 0x8009c88c: registers[rt] = MusicBankFileValue; break; // lw [8009c88c]
                case 0x23 when registers[rs] is int sequence && (uint)(sequence + immediate) == 0x8009c884: registers[rt] = MusicFileValue; break; // lw [8009c884]
                // lw [8009d3d4]: the arrival's position word (+0x231e, 80070fd8), the value the mode starts with.
                case 0x23 when registers[rs] is int word && (uint)(word + immediate) == 0x8009d3d4: if (rt != 0) registers[rt] = arrival; break;
                // A load from the program image's own data (a table) at a known address reads the installed program.
                case 0x21 or 0x25 or 0x23 when registers[rs] is int table && !Marker(table) && program.InImage((uint)(table + immediate), op == 0x23 ? 4 : 2):
                    if (rt != 0) registers[rt] = op switch { 0x21 => program.Half((uint)(table + immediate)), 0x25 => program.Half((uint)(table + immediate)) & 0xffff, _ => program.Word((uint)(table + immediate)) };
                    break;
                case 0x23 or 0x21 or 0x20 or 0x24 or 0x25 or 0x0a or 0x0b or 0x0c or 0x0e: if (rt != 0) registers[rt] = null; break; // loads, slti, andi, xori
                case 0: if (rd != 0) registers[rd] = null; break;
                default: throw new InvalidDataException($"World-map routine {routine:x8}: instruction {code:x8} is not read by the shared set-up.");
            }
        }
        for (long pc = routine; ; pc += 4)
        {
            uint code = program.Code(pc);
            if (code == 0x03e00008) return (stores, registrations, calls);
            if (code >> 26 == 3)
            {
                Step(program.Code(pc + 4));
                uint target = (uint)(pc & 0xf0000000) | (code & 0x3ffffff) << 2;
                if (target == RegisterRoutine)
                {
                    if (registers[4] is not int init || registers[5] is not int update) throw new InvalidDataException($"World-map set-up {routine:x8} registers a task with unknown routines at {pc:x8}.");
                    registrations.Add(((uint)init, (uint)update));
                }
                calls.Add((target, registers[4], registers[5], registers[6], stores.Count));
                foreach (int clobbered in new[] { 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 24, 25, 31 }) registers[clobbered] = null;
                if (target == MusicBankLoad) registers[2] = MusicBankHandleValue; else if (target == MusicOpen) registers[2] = MusicHandleValue;
                pc += 4; continue;
            }
            Step(code);
            if (pc - routine > 0x2000) throw new InvalidDataException($"World-map routine {routine:x8} has no jr $ra within 0x2000 bytes.");
        }
    }

    /// <summary>Whether the routine at <paramref name="routine"/> calls <paramref name="target"/> before its jr $ra.</summary>
    private static bool CallsRoutine(WorldMapProgram program, uint routine, uint target)
    {
        uint call = 0x0c000000 | (target >> 2 & 0x3ffffff);
        for (long pc = routine; ; pc += 4)
        {
            uint code = program.Code(pc);
            if (code == call) return true;
            if (code == 0x03e00008) return false;
            if (pc - routine > 0x1000) throw new InvalidDataException($"World-map routine {routine:x8} has no jr $ra within 0x1000 bytes.");
        }
    }

    /// <summary>The emitter calls a routine makes (80089160 start with its logged place and direction, 800894c8 stop,
    /// 80089514 release) applied to the map's emitters.</summary>
    internal static void Emitters(WorldMapCutscene map, uint routine, int[] a)
    {
        if (routine is not (EmitterStart or EmitterStop or EmitterRelease)) return;
        Emitters(map.Effects ?? throw new InvalidOperationException($"Emitter call {routine:x8} before the set-up's 80088f64."), routine, a);
    }

    /// <summary>A recorded emitter call (80089160 start, 800894c8 stop, 80089514 release) on any map's emitters: the one
    /// dispatch for the cutscenes' routines and the playable map's tasks.</summary>
    internal static void Emitters(WorldMapEffects effects, uint routine, int[] a)
    {
        if (routine is not (EmitterStart or EmitterStop or EmitterRelease)) throw new InvalidOperationException($"{routine:x8} is not an emitter call.");
        if (routine == EmitterStop) effects.StopGroup(a[0]);
        else if (routine == EmitterRelease) effects.ReleaseGroup(a[0]);
        else
        {
            // (group, place given, x, y, z, a2, direction x, y, z when a2 is given); the place's fourth halfword (+0x1a) is the
            // caller's and is not read.
            (short, short, short, short)? place = a[1] != 0 ? ((short)a[2], (short)a[3], (short)a[4], 0) : null;
            (short, short, short)? direction = a[5] != 0 ? ((short)a[6], (short)a[7], (short)a[8]) : null;
            effects.StartGroup(a[0], place, direction);
        }
    }

    // ---- instruction words ----

    private static int Signed(WorldMapProgram program, long address, uint opcode)
    {
        uint code = program.Code(address);
        if (code >> 26 != opcode) throw new InvalidDataException($"Unverified world-map cutscene constant: {address:x8} holds {code:x8}, not opcode {opcode:x}.");
        return (short)(code & 0xffff);
    }
    private static int Unsigned(WorldMapProgram program, long address, uint opcode) => Signed(program, address, opcode) & 0xffff;
    /// <summary>lui at the first address and ori (0xd) or addiu (9) at the second.</summary>
    private static int Pair(WorldMapProgram program, long upper, long lower, uint opcode = 0xd)
        => (Unsigned(program, upper, 0xf) << 16) + (opcode == 9 ? Signed(program, lower, 9) : Unsigned(program, lower, 0xd));
    private static (int, int, int) Point(WorldMapProgram program, long address) => (program.Half(address), program.Half(address + 2), program.Half(address + 4));
    private static BattlingVector SplineAt(WorldMapProgram program, long track, int place)
    {
        long at = track + (place >> 12) * 8;
        return Spline(place & 0xfff, Point(program, at), Point(program, at + 8), Point(program, at + 0x10));
    }
    private static void PlaySound(WorldMapCutscene map, long ori) => map.Call(SoundStart, Unsigned(map.Program, ori, 0xd));
    private static int SlotOf(WorldMapCutscene map, WorldMapTaskSlot slot) => Array.IndexOf(map.Tasks, slot);
    private static void Expect(WorldMapProgram program, string what, params (long Address, uint Code)[] words) => program.Expect(what, words);

    // ---- shared tasks ----

    /// <summary>The fader 800923a8 / 800925a0 (also the playable map's task 0). Init: level +0x50 = 0xf8, its tile drawn with
    /// abr 8009cca4. Update: message +4 0xc restarts a fade in, 0xd a fade out (phase +0x20 0 / 1, 8009c178 = 1). Phase 0
    /// draws the level and lowers it by 8009d3cc; below 0 it is 0, 8009c178 is cleared and the task ends (state 3). Phase 1
    /// raises it up to 0xff, where 8009c178 is cleared. Phases 0 and 1 count +0x22.</summary>
    public sealed class Fader : IWorldMapTask
    {
        public static readonly Fader Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            slot.Word(0x50, Signed(program, 0x800923dc, 9)); map.FadeLevel = slot.Word(0x50);
            return 1;
        }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program; short result = 1;
            if (slot.Message == Signed(program, 0x800925c4, 9)) { slot.Message = 0; slot.Phase = 0; map.Fading = 1; }
            else if (slot.Message == Signed(program, 0x800925d0, 9)) { slot.Message = 0; slot.Phase = 1; map.Fading = 1; }
            if (slot.Phase == 0)
            {
                map.FadeLevel = slot.Word(0x50);
                int level = slot.Word(0x50) - map.FadeStep; slot.Word(0x50, level);
                if (level < 0) { result = 3; slot.Word(0x50, 0); map.Fading = 0; }
            }
            else if (slot.Phase == 1)
            {
                map.FadeLevel = slot.Word(0x50);
                int level = slot.Word(0x50) + map.FadeStep, top = Signed(program, 0x80092ba8, 9); slot.Word(0x50, level);
                if (level >= top) { slot.Word(0x50, top); map.Fading = 0; }
            }
            else return result;
            slot.Frames++;
            return result;
        }
    }

    /// <summary>The overlook view 8007756c / 800776e0 (modes 8 and 11). Init: pitch -0x80, yaw 0x200, roll 0, distance
    /// 0x400 (20.12), screen centre y 0x78; the wanted angles +0x28 (pitch) and +0x2c (yaw) in 20.12 and their drawn copies
    /// +0x38/+0x3c; the target is the focus; camera 80096f18, then the eye swap. Update: cross (pressed 0x40) ends the loop
    /// with exit code 0; up (0x1000) / down (0x4000) move the wanted pitch by 8, held inside -0x180..0x18; left or L1
    /// (0x8004) / right or R1 (0x2008) the wanted yaw by 0x10; the drawn angles close an eighth of the gap each frame
    /// (arithmetic shift); camera, eye swap, and the yaw is left turned half round (+0x800, 12 bits) for the draw.</summary>
    public sealed class View : IWorldMapTask
    {
        public static readonly View Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "overlook view init stores", (0x80077584, 0xa4e20000), (0x8007758c, 0x3c01800a), (0x80077590, 0xa422bd3a), (0x800775a0, 0xac22d3f0), (0x800775b8, 0xa420bd3c),
                (0x800775c0, 0xaca20028), (0x800775d8, 0xac23be0c), (0x800775e0, 0xaca2002c));
            map.Pitch = (short)Signed(program, 0x80077578, 9); map.Yaw = (short)Signed(program, 0x80077588, 9); map.Roll = 0;
            map.Distance = Unsigned(program, 0x80077594, 0xf) << 16;
            slot.Word(0x28, Unsigned(program, 0x800775a4, 0xf) << 16);
            map.CentreY = Signed(program, 0x800775b0, 9);
            slot.Word(0x2c, map.Yaw << 12);
            for (int offset = 0; offset < 0x10; offset += 4) slot.Word(0x38 + offset, slot.Word(0x28 + offset));
            map.DrawForm = 0;
            Array.Copy(map.Focus, map.Target, 3);
            map.Look(); map.SwapEye();
            return 1;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "overlook view pad masks", (0x80077708, 0x30420040), (0x80077730, 0x30421000), (0x80077758, 0x30424000), (0x800777ac, 0x30428004), (0x800777d4, 0x30422008),
                (0x8007783c, 0x000210c3), (0x80077850, 0x000210c3), (0x80077920, 0x24420800), (0x80077924, 0x30420fff));
            if ((map.Pressed & 0x40) != 0) { map.Enabled = 0; map.ExitCode = 0; }
            int pitchStep = Unsigned(program, 0x80077738, 0xd), low = Unsigned(program, 0x80077778, 0xf) << 16 | 0, high = Pair(program, 0x80077788, 0x8007778c);
            if ((map.Held & 0x1000) != 0) slot.Word(0x28, slot.Word(0x28) + pitchStep);
            if ((map.Held & 0x4000) != 0) slot.Word(0x28, slot.Word(0x28) + Signed(program, 0x80077760, 9));
            int pitch = slot.Word(0x28);
            if (pitch < low) slot.Word(0x28, low); else if (high < pitch) slot.Word(0x28, high);
            if ((map.Held & 0x8004) != 0) slot.Word(0x2c, slot.Word(0x2c) + (Unsigned(program, 0x800777b4, 0xf) << 16));
            if ((map.Held & 0x2008) != 0) slot.Word(0x2c, slot.Word(0x2c) + (Unsigned(program, 0x800777dc, 0xf) << 16));
            if (slot.Word(0x38) != slot.Word(0x28) || slot.Word(0x3c) != slot.Word(0x2c))
            {
                int pitchGap = slot.Word(0x28) - slot.Word(0x38), yawGap = slot.Word(0x2c) - slot.Word(0x3c);
                slot.Word(0x38, slot.Word(0x38) + (pitchGap >> 3)); slot.Word(0x3c, slot.Word(0x3c) + (yawGap >> 3));
            }
            map.Pitch = (short)(slot.Word(0x38) >> 12); map.Yaw = (short)(slot.Word(0x3c) >> 12);
            map.Look(); map.SwapEye();
            map.Yaw = (short)((map.Yaw + Signed(program, 0x80077920, 9)) & Unsigned(program, 0x80077924, 0xc));
            return 1;
        }
    }

    /// <summary>The sky turn 80087710 / 80087734: +0x50 angle starts at 0 and turns by +0x54 = 8 a frame (12 bits); the
    /// update turns the two sky layers, landmark instances 12 and 14 (their rotations at +0x410 / +0x4b8 of the instance
    /// table): RotMatrix 8003f738 of (0, the instance's own yaw +0x1a, the angle).</summary>
    public sealed class Turn : IWorldMapTask
    {
        public static readonly Turn Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Expect(map.Program, "sky turn init", (0x80087724, 0xac400050), (0x80087728, 0xac430054));
            slot.Word(0x50, 0); slot.Word(0x54, Signed(map.Program, 0x8008771c, 9)); return 1;
        }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Expect(map.Program, "sky turn update", (0x80087760, 0x00431021), (0x80087764, 0x30420fff),
                (0x800877b0, 0x0c00fdce), (0x800877c0, 0x0c00fdce));
            slot.Word(0x50, (slot.Word(0x50) + slot.Word(0x54)) & 0xfff);
            foreach (var (load, store) in new[] { (0x8008777cL, 0x800877b4L), (0x8008778cL, 0x800877c4L) })
            {
                uint read = map.Program.Code(load), write = map.Program.Code(store);
                if (read >> 16 != 0x9602 || write >> 16 != 0x2605 || ((read & 0xffff) - 0x1a) % 0x54 != 0 || (write & 0xffff) != (read & 0xffff) + 6)
                    throw new InvalidDataException($"Unverified sky turn: {load:x8} / {store:x8} hold {read:x8} / {write:x8}, not an instance's yaw and rotation.");
                var layer = map.Instances[(int)((read & 0xffff) - 0x1a) / 0x54];
                BattlingMath.RotMatrix(0, layer.RotationY, (short)slot.Word(0x50), ref layer.Rotation); layer.Turned = true;
            }
            return 1;
        }
    }

    /// <summary>The draw tasks: 80071a50 / 80071a58 (the playable map's and modes 8, 11: terrain, landmarks, the terrain window, sea,
    /// shadows, the party's sprites and, while +0x1842 is 0, the minimap) and 80078948 / 80078950 (modes 9, 10, 12, 14..16,
    /// 18: the same without sprites, objects or minimap). Init does nothing; the update builds the view matrix of the draw
    /// form 8009d144 (form 1: <see cref="WorldMapCutscene.LookAt"/>; form 0 from the angles: <see cref="WorldMapCutscene.ViewFromAngles"/>), runs and draws the particles (80089748, 80089c78) and advances the draw clock 8009c5bc by 0x40.</summary>
    public sealed class Draw : IWorldMapTask
    {
        public static readonly Draw Map = new(0x80071a58, 0x80071a90, 0x80071b3c, 0x80071b44, 0x80071b4c, sprites: true);
        public static readonly Draw Flight = new(0x80078950, 0x80078988, 0x80078a1c, 0x80078a24, 0x80078a2c, sprites: false);
        /// <summary>80076a14 / 80076a1c (modes 13, 17): the map's draw with sprites and shadows, no minimap.</summary>
        public static readonly Draw Scripted = new(0x80076a1c, 0x80076a54, 0x80076af0, 0x80076af8, 0x80076b00, sprites: true);
        private readonly uint _update, _form, _load, _add, _store;
        private readonly System.Collections.Generic.Dictionary<uint, bool> _effects = new(), _clouds = new(), _trees = new(), _sky = new(), _terrain = new();
        public bool Sprites { get; }
        private Draw(uint update, uint form, uint load, uint add, uint store, bool sprites) { _update = update; _form = form; _load = load; _add = add; _store = store; Sprites = sprites; }
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot) => 1;
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Expect(map.Program, "draw task", (_update, 0x3c02800a), (_update + 4, 0x8c42d144), (_form, 0x0c025c91), (_load, 0x8c42c5bc), (_store, 0xac22c5bc));
            if (map.DrawForm != 0) map.LookAt(); else map.ViewFromAngles();
            // 80089748: the emitters spawn and the particles move; then the draw 80089c78 projects them with the view.
            if (!_effects.TryGetValue(_update, out bool calls)) _effects[_update] = calls = CallsRoutine(map.Program, _update, WorldMapEffects.Tick) && CallsRoutine(map.Program, _update, WorldMapParticleDraw.Address);
            map.Packets.Clear();
            if (calls)
            {
                var effects = map.Effects ?? throw new InvalidOperationException("The draw task runs the emitters before the set-up's 80088f64.");
                effects.Frame(map.NextRandom, map.Program.Yggdrasil.Arctangent);
                if (WorldMapParticleDraw.Draw(map.Program, effects, map.View, map.Target[0] >> 12, map.Target[2] >> 12, map.Package, map.Program.Projection, map.CentreY, map.Packets))
                    map.ScriptPlace = (0x1000, 0, map.ScriptPlace.Z);
            }
            // 8008615c (the trees) after the sprites; 800980d4 keeps the chunk window after the landmarks.
            if (!_trees.TryGetValue(_update, out bool trees)) _trees[_update] = trees = CallsRoutine(map.Program, _update, WorldMapTrees.Address);
            if (!_sky.TryGetValue(_update, out bool sky))
            {
                bool horizon = CallsRoutine(map.Program, _update, WorldMapSky.HorizonAddress), gradient = CallsRoutine(map.Program, _update, WorldMapSky.GradientAddress);
                if (horizon != gradient) throw new NotSupportedException($"Draw task {_update:x8} links only half of the sky (80073b04 {horizon}, 800737ec {gradient}).");
                _sky[_update] = sky = horizon;
            }
            map.SkyDrawn = sky;
            map.TreeQuads.Clear();
            if (trees)
            {
                var forest = map.Trees ?? throw new InvalidOperationException("The draw task draws the trees (8008615c) of a record without a tree table.");
                forest.Draw(map.View, map.Roll, map.Target[0] >> 12, map.Target[2] >> 12, map.Program.Projection, map.CentreY, WorldMapTrees.Cue(map.Package), map.TreeQuads);
                if (!CallsRoutine(map.Program, _update, WorldMapTrees.KeepAddress)) throw new InvalidOperationException($"Draw task {_update:x8} draws the trees without keeping their window (800980d4).");
                forest.Keep(map.Target[0], map.Target[2]);
            }
            // 80086798 at the end of the map draws (80071b60, 80076b14, 80078a40 ...): the clouds with the frame hook 8009cd40.
            if (!_clouds.TryGetValue(_update, out bool clouds)) _clouds[_update] = clouds = CallsRoutine(map.Program, _update, WorldMapClouds.DrawAddress);
            map.CloudQuads.Clear();
            if (clouds)
            {
                if (map.Clouds is { } drawn)
                {
                    int h = map.Program.Projection;
                    drawn.Draw(map.Program, (uint)map.Hook, map.View, map.Camera, map.Pitch, map.Yaw, map.Target[0], map.Target[2], h, map.CentreY, WorldMapTrees.Cue(map.Package), map.CloudQuads);
                    WorldMapQuadOrder.DrawOrder(map.CloudQuads);
                }
                else if (!map.CloudsRequested) throw new NotSupportedException($"The draw task {_update:x8} draws the clouds (80086798) its set-up did not start (800863e0).");
            }
            // 800983a0 / 8009932c (the terrain) before the clock's add: they read the draw clock as it stands.
            if (!_terrain.TryGetValue(_update, out bool terrain)) _terrain[_update] = terrain = CallsRoutine(map.Program, _update, WorldMapTerrainDraw.VisibilityAddress) && CallsRoutine(map.Program, _update, WorldMapTerrainDraw.DrawAddress);
            map.TerrainDrawn = terrain; map.TerrainClock = map.Clock;
            map.Clock += Signed(map.Program, _add, 9); return 1;
        }
    }

    /// <summary>The track 8009a3f0 the camera path flies: records of four halfwords {x, y, z, w} relative to the focus; a
    /// record whose w is -1 two records on ends it.</summary>
    public const uint Track = 0x8009a3f0;

    /// <summary>80076858: the quadratic B-spline of three short points at t (0..0xfff): weights ((1-t)^2 * 8) &gt;&gt; 12,
    /// ((1-t) t &gt;&gt; 8) + 0x8000 and (t^2 * 8) &gt;&gt; 12 (32-bit products), so the result is the point in 16.16.</summary>
    public static BattlingVector Spline(int t, (int X, int Y, int Z) p0, (int X, int Y, int Z) p1, (int X, int Y, int Z) p2)
    {
        unchecked
        {
            int u = 0x1000 - t, w0 = (u * u << 3) >> 12, w1 = (u * t >> 8) + 0x8000, w2 = (t * t << 3) >> 12;
            return new(p0.X * w0 + p1.X * w1 + p2.X * w2, p0.Y * w0 + p1.Y * w1 + p2.Y * w2, p0.Z * w0 + p1.Z * w1 + p2.Z * w2);
        }
    }

    /// <summary>
    /// The camera path 80077dc8 / 80077e68 (mode 9). Init: screen centre y 0x78, distance 0x200000, phase +0x20 and the
    /// track place +0x50, its record +0x54 and speed +0x58 cleared, the angles 0, draw form 1, the engine sound 0xa4 started
    /// (80039e60), +0x22 = 0x18. Update: while the track has three more records (<see cref="Track"/>, record = +0x50 &gt;&gt; 12)
    /// the eye is the spline of the three (<see cref="Spline"/>; x and y its upper halves, z negated) looking at (0, target
    /// y, 0) with up (0, -0x1000, 0); the view (80097244) and the angles read back from it (80097070); then the phases (jump
    /// table 0x8006fb40): 0 speeds +5 a frame for +0x22 frames, then starts emitter 8 beside the target and takes speed
    /// 0x80; 1 waits for place 0x6000; 2 slows by 2 to 0x18; 3 waits past 0x7fff; 4 slows by 1 to 4; 5 past 0x83ff fades
    /// the engine out (8003a3b8: 0 over 0x100), asks the fader to darken (message 0xd to slot 0) with blend 2 and step 4,
    /// and waits 0x50 frames in 6, which ends the loop with exit code 0. The place advances by the speed; before phase 6
    /// the engine's volume is 0x87 less an eighth of the eye's distance from the target in x and z (80094154, SquareRoot0).
    /// </summary>
    public sealed class Path : IWorldMapTask
    {
        public static readonly Path Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "camera path init", (0x80077de0, 0xac22be0c), (0x80077dec, 0xac22d3f0), (0x80077e38, 0xac22d144), (0x80077e40, 0x0c00e798), (0x80077e44, 0x348400a4), (0x80077e4c, 0xa6020022));
            map.CentreY = Signed(program, 0x80077dd8, 9); map.Distance = Unsigned(program, 0x80077de4, 0xf) << 16;
            slot.Phase = 0; slot.Word(0x58, 0); slot.Word(0x54, 0); slot.Word(0x50, 0);
            map.Roll = 0; map.Yaw = 0; map.Pitch = 0;
            map.DrawForm = Signed(program, 0x80077e30, 9);
            map.Call(SoundStart, Unsigned(program, 0x80077e44, 0xd));
            slot.Frames = (short)Signed(program, 0x80077e48, 9);
            return 1;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "camera path update", (0x80077e90, 0x2484a3f0), (0x80077ea4, 0x84830016), (0x80077ea8, 0x2402ffff), (0x80077f40, 0x0c01da16), (0x80077f6c, 0x2402f000),
                (0x80077f98, 0x00021023), (0x80077fc0, 0x0c025c91), (0x80077fd8, 0x0c025c1c), (0x80077ffc, 0x8c22fb40), (0x80078248, 0x000210c3), (0x80078254, 0x24050087), (0x80078268, 0x0c00e8b9));
            int place = slot.Word(0x50), record = place >> 12; slot.Word(0x54, record);
            long at = Track + record * 8;
            if (program.Half(at + 0x16) != -1)
            {
                var eye = SplineAt(program, Track, place);
                map.Camera[6] = 0; map.Camera[4] = 0; map.Up[2] = 0; map.Up[0] = 0; map.Up[1] = Signed(program, 0x80077f6c, 9);
                map.Camera[0] = (short)(eye.X >> 16); map.Camera[2] = (short)-(short)(eye.Z >> 16); map.Camera[1] = (short)(eye.Y >> 16);
                map.Camera[5] = (short)(map.Target[1] >> 12);
            }
            map.LookAt(); map.Angles();
            switch (slot.Phase)
            {
                case 0:
                    slot.Word(0x58, slot.Word(0x58) + Signed(program, 0x80078014, 9)); slot.Frames--;
                    if (slot.Frames >= 0) break;
                    slot.Word(0x58, Signed(program, 0x8007803c, 9)); slot.Phase++;
                    map.Call(EmitterStart, Signed(program, 0x8007802c, 9), 1, (short)((map.Target[0] >> 12) + Signed(program, 0x80078068, 9)), Signed(program, 0x80078054, 9),
                        (short)((map.Target[2] >> 12) + Signed(program, 0x80078070, 9)), 0);
                    break;
                case 1: if (slot.Word(0x50) >= Signed(program, 0x80078090, 0xa)) slot.Phase++; break;
                case 2:
                    slot.Word(0x58, slot.Word(0x58) + Signed(program, 0x800780b0, 9));
                    if (slot.Word(0x58) < Signed(program, 0x800780b8, 0xa)) { slot.Word(0x58, Signed(program, 0x800780c0, 9)); slot.Phase++; }
                    break;
                case 3: if (Signed(program, 0x800780d4, 9) < slot.Word(0x50)) slot.Phase++; break;
                case 4:
                    slot.Word(0x58, slot.Word(0x58) + Signed(program, 0x800780f8, 9));
                    if (slot.Word(0x58) < Signed(program, 0x80078100, 0xa)) { slot.Word(0x58, Signed(program, 0x80078108, 9)); slot.Phase++; }
                    break;
                case 5:
                    if (Unsigned(program, 0x80078124, 0xd) >= slot.Word(0x50)) break;
                    map.Call(SoundFade, Unsigned(program, 0x80078150, 0xd), 0, Signed(program, 0x80078144, 9));
                    map.Message(0, Signed(program, 0x8007815c, 9));
                    map.FadeBlend = Signed(program, 0x80078164, 9); map.FadeStep = Signed(program, 0x80078170, 9);
                    slot.Frames = (short)Signed(program, 0x8007817c, 9); slot.Word(0x58, 0); slot.Phase++;
                    break;
                case 6:
                    slot.Frames--;
                    if (slot.Frames > 0) break;
                    map.Enabled = 0; map.ExitCode = 0;
                    break;
            }
            slot.Word(0x50, slot.Word(0x50) + slot.Word(0x58));
            if (slot.Phase < 6)
            {
                // 80094154: the target's (0, y, 0) against the eye, x and z only, each difference made positive and shifted
                // down by 12 before it is squared.
                int distance = WorldMapSeaObjects.DistanceXZ(map.Camera[4] << 12, map.Camera[6] << 12, map.Camera[0] << 12, map.Camera[2] << 12) >> 3;
                map.Call(SoundVolume, Unsigned(program, 0x8007826c, 0xd), Signed(program, 0x80078254, 9) - distance);
            }
            return 1;
        }
    }

    /// <summary>
    /// The flight 8007828c / 800783e8 (mode 9). Init: landmark instances 1..13 hang from instance 0 (800848b4); the phase
    /// cleared; the place +0x28..+0x34 is the focus and the camera target follows it; turns +0x50 / +0x58 / +0x60 start at
    /// 0, 0x200 and 0x300 and turn by +0x54 0x40, +0x5c 0x60 and +0x64 0x50 a frame. Update: the place moves 4 map units
    /// down z a frame and the terrain window with it (8009bbbc), kept inside the map (80093354); instance 0 stands at the place; the
    /// target follows; the turns advance (12 bits) and give four rotations (RotMatrixYXZ 8004a92c: yaw +0x50, yaw +0x58,
    /// yaw +0x60 and roll +0x60) copied to the hanging instances (3, 2, 1 roll; 5, 4 yaw +0x60; 12, 8, 10, 6 yaw +0x50;
    /// 13, 9, 11, 7 yaw +0x58).
    /// </summary>
    public sealed class Flight : IWorldMapTask
    {
        public static readonly Flight Instance = new();
        private static readonly (uint Store, int Instance, int Matrix)[] Copies =
        [
            (0x800785cc, 3, 3), (0x80078610, 2, 3), (0x80078650, 1, 3), (0x8007869c, 5, 2), (0x800786e0, 4, 2), (0x8007872c, 12, 0), (0x80078770, 8, 0), (0x800787b0, 10, 0), (0x800787f0, 6, 0),
            (0x80078840, 13, 1), (0x80078884, 9, 1), (0x800788c4, 11, 1), (0x80078904, 7, 1),
        ];
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            // 8007829c..80078334: thirteen calls 800848b4(0, n), n = 1..13 (each a1 in the call's delay slot).
            for (int child = 1; child <= 13; child++)
            {
                long call = 0x800782a0 + (child - 1) * 12;
                Expect(program, "landmark hanging", (child == 1 ? 0x80078298 : call - 4, 0x00002021), (call, 0x0c02122d));
                map.Instances[Signed(program, call + 4, 9)].Parent = 0;
            }
            Expect(program, "flight init", (0x80078350, 0x24c6c5ac), (0x80078348, 0xa4400020), (0x8007837c, 0xac430054), (0x80078384, 0xac430058), (0x8007838c, 0xac43005c), (0x80078394, 0xac430060),
                (0x8007839c, 0xac400050), (0x800783a0, 0xac430064), (0x800783a8, 0x24c6be28));
            InitFocusSlot(map, slot, 0x80078378);
            return 1;
        }

        internal static void InitFocusSlot(WorldMapCutscene map, WorldMapTaskSlot slot, long firstImmediate)
        {
            var program = map.Program;
            slot.Phase = 0;
            for (int word = 0; word < 4; word++) slot.Word(0x28 + word * 4, map.Focus[word]);
            slot.Word(0x54, Signed(program, firstImmediate, 9)); slot.Word(0x58, Signed(program, firstImmediate + 8, 9)); slot.Word(0x5c, Signed(program, firstImmediate + 16, 9));
            slot.Word(0x60, Signed(program, firstImmediate + 24, 9)); slot.Word(0x50, 0); slot.Word(0x64, Signed(program, firstImmediate + 32, 9));
            for (int word = 0; word < 4; word++) map.Target[word] = slot.Word(0x28 + word * 4);
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "flight update", (0x8007840c, 0x2463bbbc), (0x80078424, 0x0c024cd5), (0x80078478, 0xac620008), (0x8007848c, 0x24a5be28), (0x800784c8, 0x30420fff),
                (0x8007856c, 0x0c012a4b), (0x80078580, 0x0c012a4b), (0x80078594, 0x0c012a4b), (0x800785a8, 0x0c012a4b));
            int step = Signed(program, 0x80078410, 9);
            slot.Word(0x30, slot.Word(0x30) + step); map.Window[2] += Signed(program, 0x80078420, 9);
            map.Wrap(slot, 0x28);
            var body = map.Instances[0];
            body.X = slot.Word(0x28) >> 12; body.Y = slot.Word(0x2c) >> 12; body.Z = slot.Word(0x30) >> 12; body.Moved = true;
            for (int word = 0; word < 4; word++) map.Target[word] = slot.Word(0x28 + word * 4);
            TurnParts(map, slot, Copies, "flight");
            return 1;
        }
    }
}