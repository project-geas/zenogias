// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace Xeno.Battle;

/// <summary>What the battle effect VM asks of the battle and the renderer. The battle presentation (the action playback
/// and the scene) implements it; the VM itself only runs instructions on task records.</summary>
public interface IBattleEffectHost
{
    /// <summary>Kernel random 8003fa38 (the battle's generator, seed 8005a1fc).</summary>
    int Random();
    /// <summary>f8 kinds 0..6: the result byte of the current action record for the task's target (800c3eb0 +
    /// (800c360c-1)*48h + 150h + target index, 800c1924).</summary>
    int ActionResult(BattleEffectTask task);
    /// <summary>f8 kind 8: the Combo flag 800c4928.</summary>
    bool ComboActive { get; }
    /// <summary>The task drew: its frame counter (+34), view index, mirror flags or drawing words changed.</summary>
    void Drew(BattleEffectTask task);
    /// <summary>A sound of a sound set: set (task +50, or the battle's common set 8005919c), number, and the sound driver
    /// routine retail calls (80039db8 / 80039e60).</summary>
    void Sound(BattleEffectTask task, object soundSet, int sound, uint routine);
    /// <summary>8003a14c: the channels playing a sound of a set stop.</summary>
    void StopSound(BattleEffectTask task, object soundSet, int sound);
    /// <summary>ca (800c1390 -> 800b39c0): the screen fader with blend mode, colour and duration byte (record +3 &gt;&gt; 1).</summary>
    void Fade(int mode, int red, int green, int blue, int duration);
    /// <summary>cb (800c13e4 -> 800b3658): the camera tremor with amplitude (80021b04 from three bytes) and duration.</summary>
    void Shake(int x, int y, int z, int duration);
    /// <summary>800aa454(slot, source mask, animation): a Gear plays an animation program on its controller (the Gear
    /// interpreter's), as an effect's a4 makes a mounted target react.</summary>
    void GearAnimation(int slot, int sourceMask, int animation);
    /// <summary>800bc404(mask): the battle camera frames the masked slots.</summary>
    void FrameCamera(int mask);
    /// <summary>Effect subs 46h / 47h / 51h on the Gear interpreter's slot 0bh (800b61f8 / 800b62c8 / 800b626c): read the
    /// ability Gear's files, set it up or play an animation, release it.</summary>
    void AbilityGear(int sub, int operand, int actorSlot, int targetMask) => throw new BattleEffectException($"Effect sub {sub:x2} ({operand}): this host has no Gear interpreter (slot 0bh).");
    /// <summary>The home of a combatant slot: x and z of its battle record (800c3eb0 + slot * 1ch + 0eh / 10h).</summary>
    (int X, int Z) Home(int slot);
    /// <summary>The character id of a combatant slot (800c3eb0 + slot * 1ch + 6).</summary>
    int Character(int slot);
    /// <summary>8b (800c1b90 -> 800bd2e4): the hit cue: every slot with a result in the current action shows it (800bd1fc),
    /// the attacker's own suppressed after a type-7 result.</summary>
    void HitCue(BattleEffectTask task);
    /// <summary>The sprite table 800ccb3c: the drawing record of a combatant slot (null: none).</summary>
    BattleEffectTask? SlotSprite(int slot);
    /// <summary>A spawn (e0) made <paramref name="child"/>.</summary>
    void Spawned(BattleEffectTask child);
    /// <summary>The task's program ended or the task was released (96, 8e on a child).</summary>
    void Released(BattleEffectTask task);
    /// <summary>MoveImage (8004495c) on the battle's one VRAM: the rectangle (x, y, width, height) is copied to (toX, toY).</summary>
    void MoveImage(int x, int y, int width, int height, int toX, int toY) => throw new BattleEffectException($"MoveImage ({x},{y},{width},{height}) -> ({toX},{toY}): this host has no VRAM.");
}

/// <summary>Default no-op <see cref="IBattleEffectHost"/> for non-battle sprite hosts (field and world map).</summary>
public class BattleEffectHostBase(Func<int> random) : IBattleEffectHost
{
    public int Random() => random();
    public virtual int ActionResult(BattleEffectTask task) => 0;
    public virtual bool ComboActive => false;
    public virtual void Drew(BattleEffectTask task) { }
    public virtual void Sound(BattleEffectTask task, object soundSet, int sound, uint routine) { }
    public virtual void StopSound(BattleEffectTask task, object soundSet, int sound) { }
    public virtual void Fade(int mode, int red, int green, int blue, int duration) { }
    public virtual void Shake(int x, int y, int z, int duration) { }
    public virtual void GearAnimation(int slot, int sourceMask, int animation) { }
    public virtual void FrameCamera(int mask) { }
    public virtual (int X, int Z) Home(int slot) => (0, 0);
    public virtual int Character(int slot) => 0;
    public virtual void HitCue(BattleEffectTask task) { }
    public virtual BattleEffectTask? SlotSprite(int slot) => null;
    public virtual void Spawned(BattleEffectTask child) { }
    public virtual void Released(BattleEffectTask task) { }
    public virtual void MoveImage(int x, int y, int width, int height, int toX, int toY) => throw new BattleEffectException($"MoveImage ({x},{y},{width},{height}) -> ({toX},{toY}): this host has no VRAM.");
}

/// <summary>An effect instruction the interpreter has no handler for, or a state the handler cannot model.</summary>
public sealed class BattleEffectException(string message) : Exception(message);

/// <summary>
/// The one battle effect interpreter: the battle sprite VM 800c11cc over the kernel handlers 8001fbe4, run per frame as
/// 80023210 runs it (each task's wait +9e counts down; at zero the step runs until an instruction sets a new wait).
/// One handler per opcode and sub-opcode, each the port of its retail routine on the task record.
/// </summary>
public sealed partial class BattleEffectVm
{
    /// <summary>How a handler leaves: 800c1ffc (advance by 8004fc40[op]), 800c11f4 (the handler set the cursor), 800c201c
    /// (stop stepping this frame).</summary>
    public enum Exit : byte { Advance, Continue, Stop }
    public delegate Exit Handler(BattleEffectVm vm, BattleEffectTask task, int at, Operands o);
    /// <summary>The operand bytes a handler reads (s1 in the retail handlers): the bytes after the opcode, or for c8 the
    /// resolved local (8001fba4) that 800c1fc8 hands to the kernel handler.</summary>
    public readonly record struct Operands(byte[] Data, int At)
    {
        public byte this[int index] => Data[At + index];
        public short S16(int index) => (short)(Data[At + index] | Data[At + index + 1] << 8);
    }
    /// <summary>A sub-opcode handler gets the operand address: the byte after the sub-opcode (c3/ec/f9) or the resolved
    /// local (e8, 8001fba4); <paramref name="local"/> tells which buffer it lies in.</summary>
    public delegate void SubHandler(BattleEffectVm vm, BattleEffectTask task, int at, Operands o);

    private static readonly Handler?[] Main = new Handler?[256];
    /// <summary>Kernel handlers of opcodes the battle table overrides, which only c8 (800c1fc8 -> 8001fbe4) reaches.</summary>
    private static readonly Handler?[] KernelOnly = new Handler?[256];
    private static readonly SubHandler?[] Subs = new SubHandler?[BattleEffectOpcodes.SubCount + 1];
    public IBattleEffectHost Host { get; }
    public readonly List<BattleEffectTask> Tasks = new();
    /// <summary>800c3628: the task that asked for the loaded ability's cast (sub 2f), until the action driver casts it.</summary>
    public BattleEffectTask? CastRequest;
    /// <summary>800c3e1c: the acting combatant's sprite (800b8048, set as an action's drawing starts).</summary>
    public BattleEffectTask? Actor;
    /// <summary>800d363c / 800d3678: the action's target sprites in slot order (800beeb4 over the action's target mask),
    /// or the actor alone when the mask names none (800bf3e8).</summary>
    public readonly List<BattleEffectTask> Targets = new();
    /// <summary>800d3634: the action's target mask (record +14e, or 1 &lt;&lt; target of an event attack).</summary>
    public int TargetMask;
    /// <summary>For reports: tasks spawned, camera controllers started, the most tasks alive at once.</summary>
    public int Spawns, ControllersStarted, MostTasks;
    /// <summary>800c3624: set by 8f.</summary>
    public bool SignalRaised;
    /// <summary>80059428: a global pause (a7 with bit 7) of n frames.</summary>
    public int GlobalPause;
    /// <summary>80059198: frames skipped per step (0 in battle; kept for the formulas that scale by it + 1).</summary>
    public int FrameSkip;
    /// <summary>8005919c: the battle's common sound set (b0), null = none.</summary>
    public object? CommonSounds;
    /// <summary>800c3558 +41: the running fader's blend mode, which a ca record with mode byte 0 keeps (800b3b6c: 1 without
    /// a fader).</summary>
    public int? FaderMode;

    public BattleEffectVm(IBattleEffectHost host) => Host = host;

    public static bool Implemented(int opcode, int sub = -1) =>
        opcode < 0x40 || (sub >= 0 ? sub <= BattleEffectOpcodes.SubCount && Subs[sub] != null && Main[opcode] != null : Main[opcode] != null);

    private static void Register(Handler handler, params int[] opcodes) { foreach (int op in opcodes) Main[op] = handler; }
    private static void RegisterSub(SubHandler handler, params int[] subs) { foreach (int sub in subs) Subs[sub] = handler; }

    /// <summary>Diagnostic seam: the sprite program traces (the task, the opcode and the word it writes). Null (the
    /// default) costs nothing.</summary>
    public static Action<string>? Trace;

    /// <summary>[800591a8]: the battle's sprite scale (2000h, written by 80024f40 and 800b8870 and never otherwise).</summary>
    public const int BattleScale = 0x2000;

    /// <summary>80023538: start the program of <paramref name="header"/> (a bank offset) on the task.</summary>
    public void Start(BattleEffectTask task, byte[] bank, int header)
    {
        task.Code = bank; task.Header = header;
        int flags = bank[header] | bank[header + 1] << 8;
        task.Cursor = BattleEffectDecoder.ProgramOf(bank, header);
        task.VmWord = (task.VmWord & 0xffcfffffu) | (uint)(flags & 3) << 20;
        task.ViewTable = header + 4 + (bank[header + 4] | bank[header + 5] << 8);
        int gravity = (flags >> 2) & 0x3f; if ((gravity & 0x20) != 0) gravity |= -0x40;
        int a1 = gravity << 10, skip = FrameSkip + 1, a0 = skip * skip * task.S16(0x82);
        if (a0 < 0) a0 += 0xfff;
        int inverse = 0x10000 / Math.Max(1, task.TimeFactor);
        int g = a1 * (a0 >> 12); int square = inverse * inverse; if (square < 0) square += 0xff;
        long scaled = (long)g * (square >> 8); if (scaled < 0) scaled += 0xff;
        task.Set32(0x1c, (int)(scaled >> 8));
        if ((flags & 0x800) == 0) { task.Set32(0x14, 0); task.Set32(0x10, 0); task.Set32(0xc, 0); task.Set32(0x18, 0); }
        // 80023680..8002370c, a task with a drawing object: without header flag bit 12 the object's angles are cleared and its
        // matrix built (80022090); without bit 13 in a battle (800591ad) the scale becomes [800591a8] (2000h, 80022000); in a
        // battle the matrix is built again.
        if (task.HasObject)
        {
            if ((flags & 0x1000) == 0) { task.SetObject16(0, 0); task.SetObject16(2, 0); task.SetObject16(4, 0); ObjectRotation(task); }
            if (OverlayStep)
            {
                if ((flags & 0x2000) == 0) SetScale(task, BattleScale);
                ObjectRotation(task);
            }
        }
        task.LocalStack = 0x10; task.Set16(0x30, 0);
        uint word = task.VmWord & 0xfffff801u & 0xf03fffffu & 0xcfffffffu;
        task.VmWord = word | 0x20000000u | 0x1f800u;
        task.Wait = 1;
        // 800237b8..800237e8: a sprite carrying a travel record (+7c) and outside a battle (+a8 bit 0) starts with the
        // record's vertical speed +0, gravity +4 and signal +0c cleared (the field's landing test reads +0c).
        if (task.Travel != null && task.Travelling) { task.SetTravel32(4, 0); task.SetTravel32(0, 0); task.SetTravel16(0xc, 0); }
    }

    /// <summary>The arena ground the sprites stand on (800ba8f4); null = no terrain (the ground stays at the sprite's y).</summary>
    public BattleTerrain? Terrain;
    /// <summary>800c3622: the battle voice bank is loaded; 800c3626: the slots that spoke in this action.</summary>
    public bool VoiceLoaded;
    public int VoicedMask;
    /// <summary>The common effect bank (directory 44 file 0) bd spawns from.</summary>
    public Xeno.Disc.SpriteBank? CommonBank;
    /// <summary>800c3664: the battle sprites are paused (800bac50 skips them).</summary>
    public bool Paused;
    private readonly List<Watch> _watches = new();

    /// <summary>One battle frame of every task, newest first as the kernel's update list runs (8001c964, <see cref="NextSerial"/>),
    /// with the list's other objects (<see cref="Objects"/>) in their places: the battle sprite tick 800bac50 (the VM countdown 80023210, then the motion
    /// 80022cdc; again when +ac bit 6 is set), then the per-task watchers (distance task 800bf73c, approach callback
    /// 800b5854) in the order they were armed. A c3 54 met in a task's step runs the screen warp's own VSync loop inside the
    /// opcode (801fc898): the frame stops right after it (<see cref="FrameHeld"/>) while <see cref="HoldFrame"/> plays the
    /// warp, and the next call goes on from there: the rest of that task's step and tick, then the frame's other tasks.</summary>
    public void Frame()
    {
        if (_frameRun == null)
        {
            if (GlobalPause > 0) { GlobalPause--; return; }
            _inTaskLoop = false; _stepHeld = false; _heldSteps.Clear(); _frameRun = FrameRun().GetEnumerator();
        }
        else if (ScreenWarp != null) throw new BattleEffectException("The battle frame is resumed while the screen warp still holds it.");
        if (_frameRun.MoveNext()) return;
        _frameRun.Dispose(); _frameRun = null;
    }

    /// <summary>The frame stopped inside a task's step at a c3 54 and goes on with the next <see cref="Frame"/> call.</summary>
    public bool FrameHeld => _frameRun != null;
    private IEnumerator<bool>? _frameRun;
    /// <summary>A c3 54 in the frame's own task step (not a nested one) stopped the step; set by the handler.</summary>
    private bool _stepHeld;
    private int _stepDepth;
    private bool _inTaskLoop;

    /// <summary>The countdown passes of a task (80023210 / the sprite tick's one), each yielding while a c3 54 holds the frame
    /// and then finishing the steps it stopped (<see cref="ResumeSteps"/>).</summary>
    private IEnumerable<bool> Countdowns(BattleEffectTask task, int passes)
    {
        for (int pass = 0; pass < passes; pass++)
        {
            Countdown(task);
            foreach (bool held in ResumeSteps()) yield return held;
        }
    }

    /// <summary>The steps a c3 54 stopped, innermost first: each level's step goes on when the instruction that held it left
    /// the step running (its handler returned advance / continue), so a nested step (82's, 800c1e5c) finishes and then its
    /// caller's step ends or goes on as the caller's handler decided. Held again inside a level, the levels outside it wait
    /// behind the new hold.</summary>
    private IEnumerable<bool> ResumeSteps()
    {
        while (_stepHeld)
        {
            yield return true;
            _stepHeld = false;
            var levels = _heldSteps.ToArray(); _heldSteps.Clear();
            for (int level = 0; level < levels.Length; level++)
            {
                if (levels[level].GoesOn) Step(levels[level].Task);
                if (_stepHeld) { _heldSteps.AddRange(levels[(level + 1)..]); break; }
            }
        }
    }
    /// <summary>The steps unwound by the hold, innermost first, with whether each goes on after the instruction it stopped in.</summary>
    private readonly List<(BattleEffectTask Task, bool GoesOn)> _heldSteps = new();

    private IEnumerable<bool> FrameRun()
    {
        // 8001c964: the update list newest first (NextSerial); the hit display's objects run in their places.
        foreach (var (task, serial) in PassOrder())
        {
            if (task == null) { Objects!.Update(serial); continue; }
            if (Paused || task.Released) continue;
            task.Follow?.Invoke(task);
            if (task.Ticker == BattleEffectTicker.ModuleDrawing) { if (task.ModuleDrawing!.Tick()) EndTask(task); continue; }
            // 800bac50 / 800bab0c do nothing while 800c3664 is set (sub 11).
            if (task.Ticker == BattleEffectTicker.Sprite && CombatantsFrozen) continue;
            _inTaskLoop = true;
            if (task.Ticker == BattleEffectTicker.Orbit) { foreach (bool held in Orbit(task)) yield return held; _inTaskLoop = false; if (task.Cursor < 0) EndTask(task); continue; }
            if (task.Ticker == BattleEffectTicker.Sprite)
            {
                for (int pass = 0; pass < ((task.SpeedWord & 0x40) != 0 ? 2 : 1); pass++) { foreach (bool held in Countdowns(task, 1)) yield return held; Motion(task); }
                _inTaskLoop = false; continue;
            }
            // 80022df4 / 800bc018: countdown and motion (a controller publishes its position); at the program's end the
            // task's end callback runs (the default release, or the controller's 800bbee0); with +ac bit 6 a second pass.
            for (int pass = 0; pass < 2; pass++)
            {
                foreach (bool held in Countdowns(task, FrameSkip + 1)) yield return held;
                Motion(task);
                if (task.Ticker == BattleEffectTicker.CameraController) Camera!.PublishController(task);
                if (task.Cursor < 0) { EndTask(task); break; }
                if ((task.SpeedWord & 0x40) == 0) break;
            }
            _inTaskLoop = false;
        }
        Objects?.EndPass();
        TickWatches();
        TickPins();
        TickArenaTint();
        DrawModelMatrices();
        Tasks.RemoveAll(task => task.Released);
        BuildFrames();
        if (Tasks.Count > MostTasks)
        {
            MostTasks = Tasks.Count;
            if (Environment.GetEnvironmentVariable("BATTLEFX_TASKS") == "1") Console.WriteLine("TASKS " + string.Join(' ', Tasks.Select(t => $"{t.Name}@{t.Cursor:x}w{t.Wait}f{t.Frame}m{t.U32(0x3c) & 3}t{(t.U32(0x40) >> 13) & 15}")));
        }
    }

    /// <summary>The battle camera whose effect controllers (drawing types 0a..0d) this interpreter runs; null = none.</summary>
    public BattleCamera? Camera
    {
        get => _camera;
        set { _camera = value; if (value != null) value.ReleaseController = Release; }
    }
    private BattleCamera? _camera;
    /// <summary>The GTE geometry offset the battle draws with (the camera's; the draw context's 0xa0, 0xa4 without one).</summary>
    public (int X, int Y) GeomOffset => _camera is { } camera ? (camera.GeomOffsetX, camera.GeomOffsetY) : (BattleCamera.OffsetX, BattleCamera.OffsetY);
    /// <summary>8004a12c SetGeomOffset: the battle camera owns the offset.</summary>
    public void SetGeomOffset(int x, int y)
    {
        var camera = _camera ?? throw new BattleEffectException("SetGeomOffset (8004a12c) needs the battle camera, which owns the geometry offset.");
        camera.GeomOffsetX = x; camera.GeomOffsetY = y;
    }

    /// <summary>A task's end callback (kernel +0c): a camera controller's 800bbee0, otherwise the task is released. A sprite
    /// task's end (80022eb8) first releases the tasks it spawned when its +ac bit 5 is set (80022f34..80022f4c: 8001ce74 on
    /// its object; c3 24 / c3 25 set the bit for their module drawings, whose own end 8001d19c frees and uncounts them).</summary>
    private void EndTask(BattleEffectTask task)
    {
        if (task.Ticker == BattleEffectTicker.CameraController && _camera != null) { _camera.EndController(task); return; }
        if (task.Ticker is BattleEffectTicker.Sprite or BattleEffectTicker.EndsWithProgram && (task.SpeedWord & 0x20) != 0) ReleaseChildren(task);
        Release(task);
    }

    /// <summary>The task leaves the task list (8001cd94 / 8001cb48 / 800320e8). A sprite task's free (80022eb8) first
    /// releases its children when +ac bit 5 is set (80022f34..80022f4c -> 8001ce74): the module drawings c3 24 / c3 25 make
    /// (801fc7b0, 801fc6fc set the bit) end with the task they draw; then when +b0 bit 11 (0x800, spawned children) is set
    /// (80022f54..80022f6c -> 8001d034) it clears +70 (Parent) on every surviving child so 98 (800c1e14) and other parent
    /// readers see no parent.</summary>
    public void Release(BattleEffectTask task)
    {
        if (task.Released) return;
        if ((task.SpeedWord & 0x20) != 0) ReleaseChildren(task);
        if ((task.U32(0xb0) & 0x800) != 0)
        {
            foreach (var other in Tasks) if (ReferenceEquals(other.Parent, task)) other.Parent = null;
            task.Children.Clear();
        }
        task.Released = true; task.Cursor = -1; task.Parent?.Children.Remove(task); Uncount(task); Host.Released(task);
    }

    /// <summary>Kernel ratan2 8004b32c (octant 80057030 of the boot executable); needed by the facing routines.</summary>
    public Xeno.Battling.BattlingArctangent? Arctangent;

    /// <summary>80023124(to, from): the heading from (fromX, fromZ) toward (toX, toZ): -ratan2(dz, dx) &amp; fff.</summary>
    public int Angle(int fromX, int fromZ, int toX, int toZ)
    {
        var arctangent = Arctangent ?? throw new BattleEffectException("The battle effect interpreter needs the kernel arctangent (8004b32c) to face a point.");
        return -arctangent.Atan2((short)toZ - (short)fromZ, (short)toX - (short)fromX) & 0xfff;
    }

    /// <summary>80021fe0: heading +32 and the velocity from it (80022974).</summary>
    public void SetHeading(BattleEffectTask task, int heading) { task.Set16(0x32, heading); Velocity(task); }

    /// <summary>800223b0: the drawing direction +80 and, for a sprite with a set (+48), the view: mode 0 one view (mirrored
    /// past half a turn), 1 three views plus a mirrored one, 2 five views plus three mirrored; the view table +54 and
    /// index +a8 bits 17..19 follow. A view change after the program has drawn replays it (80022660).</summary>
    public void Direction(BattleEffectTask task, int heading)
    {
        task.Set16(0x80, heading);
        uint speed = ((heading + 0x400) & 1) != 0 ? task.SpeedWord | 4u : task.SpeedWord & ~4u; task.SpeedWord = speed;
        if (task.Animations == null || task.Header < 0) return;
        int old = (int)((task.VmWord >> 17) & 7), mode = (int)((task.VmWord >> 20) & 3), view, header = task.Header;
        bool mirror;
        int Table(int index) => header + index * 2 + 4 + (task.Code[header + index * 2 + 4] | task.Code[header + index * 2 + 5] << 8);
        switch (mode)
        {
            case 0: mirror = ((heading + 0x400) & 0xfff) > 0x800; view = 0; task.ViewTable = Table(0); break;
            case 1:
                view = ((short)heading + 0x600) >> 10 & 3;
                if (view < 3) { mirror = false; task.ViewTable = Table(view); } else { mirror = true; task.ViewTable = Table(1); }
                break;
            case 2:
                view = ((short)heading + 0x500) >> 9 & 7;
                if (view < 5) { mirror = false; task.ViewTable = Table(view); } else { view = (view - 5) ^ 3; mirror = true; task.ViewTable = Table(view); }
                break;
            default: return;
        }
        task.SpeedWord = mirror ? task.SpeedWord | 4u : task.SpeedWord & ~4u;
        task.VmWord = (task.VmWord & 0xfff1ffffu) | (uint)(view & 7) << 17;
        if (old != (view & 7))
        {
            // 800225cc..80022614: the program restarts (view-table index 63, no draws) and 80022660 replays it to the
            // instruction and draw count it had reached; the wait is kept.
            int wait = task.Wait, cursor = task.Cursor, draws = (int)((task.VmWord >> 22) & 0x3f);
            task.VmWord = (task.VmWord | 0x1f800u) & 0xf03fffffu;
            task.Cursor = BattleEffectDecoder.ProgramOf(task.Code, header);
            Replay(task, cursor, draws);
            task.Wait = wait;
        }
        uint drawing = task.U32(0x3c) & ~8u; drawing |= (((task.SpeedWord >> 3) ^ (task.SpeedWord >> 2)) & 1u) << 3; task.Set32(0x3c, drawing);
        Host.Drew(task);
    }

    /// <summary>80022660: re-runs the program from its start to <paramref name="target"/> with <paramref name="draws"/> draws:
    /// drawing opcodes draw (holds unscaled; 40..7f keep the preceding hold), b3 sets the view-table index, be draws its packed frame (advancing by the
    /// length table's 2, as retail does), e2 calls; 80..82 stop it; 86, 87 and 97 stop at the target; everything else is
    /// skipped by its length.</summary>
    private void Replay(BattleEffectTask task, int target, int draws)
    {
        // 80022750..80022790: 00..3f assign s3, while 40..7f retain it without changing the frame.
        // Before the first assignment s3 belongs to the native caller, not to the sprite. Its only use here is
        // accumulating +9e, which Direction restores after replay; do not manufacture a duration for that case.
        int? hold = null;
        for (int guard = 0; guard < 100000; guard++)
        {
            int at = task.Cursor;
            if (at == target && (int)((task.VmWord >> 22) & 0x3f) == draws) return;
            if ((uint)at >= (uint)task.Code.Length)
                throw new BattleEffectException($"Battle sprite {task.Name}: the view replay (80022660) ran past its program (0x{at:x} of 0x{task.Code.Length:x}) looking for instruction 0x{target:x} with {draws} draws (now {(task.VmWord >> 22) & 0x3f}).");
            int op = task.Code[at];
            if (op < 0x80)
            {
                task.Cursor = at + 1;
                if (op < 0x10) SetFrame(task, task.Frame + 1);
                else if (op < 0x20) { uint word = task.VmWord; int index = (int)((word >> 11) + 1) & 0x3f; task.VmWord = (word & 0xfffe07ffu) | (uint)index << 11; ViewFrame(task); }
                else if (op < 0x30) SetFrame(task, task.Frame - 1);
                if (op < 0x40) hold = (op & 15) + 1;
                uint vm = task.VmWord; int count = (int)((vm >> 22) + 1) & 0x3f;
                vm = (vm & 0xf03fffffu) | (uint)count << 22;
                if (hold is { } ticks) task.Wait = task.Wait + ticks;
                if (count == 0) vm = (vm & 0xf03fffffu) | 63u << 22;
                task.VmWord = vm; continue;
            }
            switch (op)
            {
                case 0x80: case 0x81: case 0x82: return;
                case 0x86: case 0x87: case 0x97: if (at == target) return; break;
                case 0xb3: task.VmWord = (task.VmWord & 0xfffe07ffu) | (uint)((sbyte)task.Code[at + 1] & 0x3f) << 11; break;
                case 0xbe:
                {
                    int word = S16(task.Code, at + 1);
                    uint speed = (task.SpeedWord & ~8u) | (uint)((word >> 6) & 8); task.SpeedWord = speed;
                    task.Set32(0x3c, (task.U32(0x3c) & ~8u) | ((((speed >> 3) ^ (speed >> 2)) & 1u) << 3));
                    if (task.Frame != (word & 0x1ff)) SetFrame(task, word & 0x1ff);
                    task.Wait = task.Wait + 1 + ((word >> 11) & 0xf);
                    break;
                }
                case 0xe2:
                {
                    int ret = at + 3, sp = task.LocalStack - 3; task.LocalStack = sp;
                    if (0x8e + (sbyte)task.LocalStack < 0 || 0x90 + (sbyte)task.LocalStack >= task.Record.Length)
                        throw new BattleEffectException($"Battle sprite {task.Name}: the view replay (80022660) pushed past the task record (stack byte {task.LocalStack}, call at 0x{at:x}) looking for instruction 0x{target:x} with {draws} draws (now {(task.VmWord >> 22) & 0x3f}).");
                    task.Record[0x8e + sp] = (byte)ret; task.Record[0x8f + sp] = (byte)(ret >> 8); task.Record[0x90 + sp] = (byte)(ret >> 16);
                    task.Cursor = at + S16(task.Code, at + 1); continue;
                }
            }
            task.Cursor = at + BattleEffectOpcodes.TableLength(op);
        }
        throw new BattleEffectException($"Battle sprite {task.Name}: the view replay (80022660) did not reach its instruction 0x{target:x}.");
    }

    /// <summary>One frame of every armed watcher; true when any ended.</summary>
    public int TickWatches() { int ended = 0; foreach (var watch in _watches.ToArray()) if (watch.Tick(this)) { _watches.Remove(watch); ended++; } return ended; }
    public int Watching => _watches.Count;

    /// <summary>80023210: the wait counts down; at zero the step runs.</summary>
    public void Countdown(BattleEffectTask task)
    {
        if (task.Cursor < 0) return;
        int wait = task.Wait; if (wait == 0) return;
        task.Wait = wait - 1;
        if (task.Wait == 0) Step(task);
    }

    /// <summary>80022cac: a motion term scaled by +3a (1/1024; 0 = unscaled).</summary>
    internal static int MotionScale(BattleEffectTask task, int value)
    {
        int scale = task.U16(0x3a); if (scale == 0) return value;
        int scaled = value * scale; if (scaled < 0) scaled += 0x3ff; return scaled >> 10;
    }

    /// <summary>80022cdc: x and z advance by their velocities, then the vertical motion 80022b2c.</summary>
    public void Motion(BattleEffectTask task, bool verticalOnly = false)
    {
        if (!verticalOnly)
        {
            task.Set32(0, task.S32(0) + (MotionScale(task, task.S32(0xc) >> 4) << 4));
            task.Set32(8, task.S32(8) + (MotionScale(task, task.S32(0x14) >> 4) << 4));
        }
        int vy = task.S32(0x10), gravity = task.S32(0x1c);
        if ((task.U32(0x3c) & 0x04000000u) != 0)
        {
            task.Set32(4, task.S32(4) + (MotionScale(task, vy >> 4) << 4)); task.Set32(0x10, vy + gravity); return;
        }
        Ground(task);
        int ground = task.S16(0x84);
        if (vy > 0 && gravity > 0)
        {
            if (task.S16(6) == ground) return;
            int y = task.S32(4) + (MotionScale(task, vy >> 4) << 4); task.Set32(4, y);
            if ((y >> 16) < ground) { task.Set32(0x10, vy + gravity); return; }
            // Landing: bounce with the elasticity +a8 bits 1..10 (/256), at rest when slower than gravity.
            int bounce = -vy * (int)((task.VmWord >> 1) & 0x3ff); if (bounce < 0) bounce += 0xff; bounce >>= 8;
            task.Set32(4, ground << 16); task.Set32(0x10, Math.Abs(bounce) < Math.Abs(gravity) ? 0 : bounce);
            return;
        }
        int lifted = task.S32(4) + (MotionScale(task, vy >> 4) << 4); task.Set32(4, lifted);
        if ((lifted >> 16) >= ground) task.Set32(4, ground << 16);
        task.Set32(0x10, vy + gravity);
    }

    /// <summary>800ba8f4: the ground triangle (+78) and height (+84) under the task.</summary>
    public void Ground(BattleEffectTask task)
    {
        if (Terrain == null) { task.Set32(0x78, -1); task.Set16(0x84, task.S16(6)); return; }
        var (triangle, height) = Terrain.Ground(task.S16(2), task.S16(6), task.S16(0xa), task.S32(0x78));
        task.Set32(0x78, triangle); task.Set16(0x84, height);
    }

    /// <summary>800b57e4: SquareRoot0 of the squared (s16) differences between the destination +a0/+a2/+a4 and the position.</summary>
    public static int Distance(BattleEffectTask task)
    {
        int dx = (short)(task.S16(0xa0) - task.S16(2)), dy = (short)(task.S16(0xa2) - task.S16(6)), dz = (short)(task.S16(0xa4) - task.S16(0xa));
        return Xeno.Battling.BattlingMath.SquareRoot0(unchecked(dx * dx + dy * dy + dz * dz));
    }

    /// <summary>Sets the destination +a0/+a2/+a4 a distance task or approach callback measures to.</summary>
    public static void SetDestination(BattleEffectTask task, int x, int y, int z) { task.Set16(0xa0, x); task.Set16(0xa2, y); task.Set16(0xa4, z); }

    /// <summary>800bf7c8: a distance task on <paramref name="task"/>: each frame (800bf73c) it measures the distance to the
    /// destination; when it has grown or fallen below <paramref name="threshold"/>, <paramref name="arrived"/> runs and the
    /// task ends. Battle events walk sprites with it (801e95e4); sets +ac bit 5.</summary>
    public void WatchDistance(BattleEffectTask task, int threshold, Action<BattleEffectTask> arrived, int? previous = null)
    {
        _watches.Add(new Watch(task, previous ?? Distance(task), threshold, -1, task.Animation, arrived));
        task.SpeedWord |= 0x20;
    }

    /// <summary>800b5924 (fb): an approach callback: when the distance to the destination has grown or fallen below the
    /// radius, the task waits one tick and continues at <paramref name="target"/> (800b5854); the watch ends then, or when
    /// the task stops (wait 0) or changes animation.</summary>
    public void WatchApproach(BattleEffectTask task, int radius, int target, int? previous = null, int? animation = null)
    {
        _watches.Add(new Watch(task, previous ?? Distance(task), radius, target, animation ?? task.Animation, null));
        task.SpeedWord |= 0x20;
    }

    private sealed class Watch(BattleEffectTask task, int previous, int threshold, int target, int animation, Action<BattleEffectTask>? arrived)
    {
        private int _previous = previous;
        public bool Tick(BattleEffectVm vm)
        {
            if (task.Released) return true;
            int distance = Distance(task); bool fired = _previous < distance || distance < threshold; _previous = distance;
            if (arrived != null) { if (fired) arrived(task); return fired; }
            if (fired) { task.Wait = 1; task.Cursor = target; }
            return fired || task.Wait == 0 || task.Animation != animation;
        }
    }

    /// <summary>800c11cc: run instructions until one sets a wait or stops.</summary>
    public void Step(BattleEffectTask task)
    {
        _stepDepth++;
        try
        {
            for (int guard = 0; guard < 100000; guard++)
            {
                if (task.Wait != 0 || task.Cursor < 0) return;
                bool goesOn = Execute(task);
                if (_stepHeld) { _heldSteps.Add((task, goesOn)); return; }
                if (!goesOn) return;
            }
        }
        finally { _stepDepth--; }
        throw new BattleEffectException($"Battle effect task {task.Name}: 100000 instructions without a wait at bank offset 0x{task.Cursor:x}.");
    }

    /// <summary>LoadImage (80044894) for fc: x, y, width, height and the words; null = no VRAM owner attached.</summary>
    public Action<int, int, int, int, ushort[]>? UploadVram;

    /// <summary>80059310 / 80050108: the texture page and mode the next model build takes (8d, 8002cc10).</summary>
    public int ModelTexturePage, ModelTextureMode;

    /// <summary>800591ad: the battle overlay's step 800c11cc stands in for the kernel's own step 800248d4 (800248f4 tests the
    /// byte on every step). The battle sets it; outside a battle (field, world map, menus) every sprite program runs on the
    /// kernel step.</summary>
    public bool OverlayStep { get; init; } = true;

    /// <summary>The kernel step's s3 as its caller left it, the hold of a 40..7f draw (800248d4 sets s3 only for 00..3f);
    /// null where the caller is not modelled (such a draw is refused). The field main loop (80077e88) sets s3 = 0xff at
    /// 80078170 and keeps it: 8007554c -> 800752c8 -> 80023210 and 8001c964 -> 80022df4 -> 80023210 never write s3.</summary>
    public int? KernelStepCallerDuration { get; init; }

    /// <summary>One instruction of the step (800c11cc from its loop head 800c11f4, or the kernel's 800248d4 from 8002490c);
    /// false when it left the step (800c201c / 80024f00).</summary>
    public bool Execute(BattleEffectTask task)
    {
        int at = task.Cursor, op = task.Code[at];
        if (op < 0x80) { Draw(task, op); return false; }
        var handler = (OverlayStep ? Main[op] : KernelStepHandler(op)) ?? throw Unimplemented(task, at, op, -1);
        switch (handler(this, task, at, new Operands(task.Code, at + 1)))
        {
            case Exit.Advance: task.Cursor += BattleEffectOpcodes.TableLength(op); return true;
            case Exit.Continue: return true;
            default: return false;
        }
    }

    /// <summary>
    /// The kernel step 800248d4 (table 800186e0, opcodes 80..fa): 80 81 82 85 86 87 8e 98 a7 be c8 d4 e1 e2 e4 fa are inline
    /// and do what the battle step's entries do (the same handlers serve both); every other opcode goes to the kernel handler
    /// 8001fbe4 (<see cref="KernelHandlerOf"/>), and the cursor advances by 8004fc40[op].
    /// </summary>
    private static Handler? KernelStepHandler(int op) => BattleEffectOpcodes.KernelStepInline(op) ? Main[op] : KernelHandlerOf(op);

    /// <summary>The port of kernel handler 8001fbe4 for <paramref name="op"/>: an opcode outside its table (below 8a, past
    /// fc) or whose entry is the common exit 80021ab8 does nothing; one the battle table leaves to the kernel (800c1fe4) is
    /// the <see cref="Main"/> handler; one the battle overrides has its kernel port in <see cref="KernelOnly"/>.</summary>
    private static Handler? KernelHandlerOf(int op)
    {
        uint kernel = BattleEffectOpcodes.KernelHandler(op);
        if (kernel is 0 or BattleEffectOpcodes.KernelExit) return NoOperation;
        return BattleEffectOpcodes.BattleHandler(op) == BattleEffectOpcodes.DefaultHandler ? Main[op] : KernelOnly[op];
    }
    /// <summary>The kernel step has a handler for <paramref name="op"/> (draws 00..3f included).</summary>
    public static bool KernelStepImplemented(int op) => op < 0x40 || op >= 0x80 && KernelStepHandler(op) != null;
    private static readonly Handler NoOperation = static (vm, task, at, o) => Exit.Advance;

    /// <summary>80023210: (80059198 + 1) passes of the countdown; a pass that brings the wait to zero runs the step.</summary>
    public void Tick(BattleEffectTask task)
    {
        for (int pass = 0; pass <= FrameSkip; pass++) Countdown(task);
    }

    internal BattleEffectException Unimplemented(BattleEffectTask task, int at, int op, int sub)
    {
        int length = Math.Min(BattleEffectOpcodes.Length(op), task.Code.Length - at);
        string operands = Convert.ToHexString(task.Code, at + 1, Math.Max(0, length - 1)).ToLowerInvariant();
        string handler = sub >= 0 ? $"sub {sub:x2} handler {BattleEffectOpcodes.SubHandler(sub):x8}" : !OverlayStep ? $"kernel step 800248d4 -> 8001fbe4 handler {BattleEffectOpcodes.KernelHandler(op):x8}" : $"handler {BattleEffectOpcodes.BattleHandler(op):x8}" + (BattleEffectOpcodes.KernelHandler(op) != 0 && BattleEffectOpcodes.BattleHandler(op) == BattleEffectOpcodes.DefaultHandler ? $" -> kernel {BattleEffectOpcodes.KernelHandler(op):x8}" : "");
        if (Environment.GetEnvironmentVariable("BATTLEFX_DUMP") is { } dump) System.IO.File.WriteAllBytes(dump, task.Code);
        return new BattleEffectException($"{(OverlayStep ? "Battle effect interpreter" : "Sprite program interpreter")}: opcode {op:x2}{(sub >= 0 ? $" {sub:x2}" : "")} ({handler}) not implemented; operands {operands}; task {task.Name} at bank offset 0x{at:x}.");
    }

    /// <summary>800c11cc for 00..3f: 00 frame + 1, 10 next view-table entry (80022d44), 20 frame - 1, 30 hold; the drawing
    /// is held (op &amp; 15) + 1 ticks scaled by the time factor, at least one.</summary>
    private void Draw(BattleEffectTask task, int op)
    {
        task.Cursor++;
        if (op >= 0x40)
        {
            // 800248d4 (the kernel step) skips the frame change for 30..7f and sets its duration s3 only below 0x40
            // (800249c0): 40..7f hold for the caller's s3. The battle step 800c11cc has no such caller value: refused.
            if (OverlayStep || KernelStepCallerDuration is not { } inherited) throw new BattleEffectException($"Battle effect opcode {op:x2} at bank offset 0x{task.Cursor - 1:x} (task {task.Name}): 800c11cc leaves the duration register unset for 40..7f.");
            Hold(task, inherited); return;
        }
        if (op < 0x10) SetFrame(task, task.Frame + 1);
        else if (op < 0x20)
        {
            uint word = task.VmWord; int index = (int)((word >> 11) + 1) & 0x3f;
            task.VmWord = (word & 0xfffe07ffu) | (uint)index << 11;
            ViewFrame(task);
        }
        else if (op < 0x30) SetFrame(task, task.Frame - 1);
        Hold(task, (op & 15) + 1);
    }

    /// <summary>800c12b8..800c1338: add a drawing hold of <paramref name="ticks"/> (time-scaled) and count the draw.</summary>
    internal static void Hold(BattleEffectTask task, int ticks)
    {
        int scaled = ticks * task.TimeFactor; if (scaled < 0) scaled += 0xff; scaled >>= 8; if (scaled == 0) scaled = 1;
        uint word = task.VmWord; int draws = (int)((word >> 22) + 1) & 0x3f;
        word = (word & 0xf03fffffu) | (uint)draws << 22;
        task.Wait = task.Wait + scaled;
        if (draws == 0) word = (word & 0xf03fffffu) | 63u << 22; // 800c1324 -> 800c1ed8: saturates at 63
        task.VmWord = word;
    }

    /// <summary>8001d2b0: a sprite (+3c mode 1) takes frame +34, clears +40 bit 20 and is queued for composition (+40 bit 17,
    /// the list at gp+20 that the composer 8001f8e8 walks; the picture is the host's); any other task's +34 becomes 0.</summary>
    internal void SetFrame(BattleEffectTask task, int frame)
    {
        if ((task.U32(0x3c) & 3) != 1) { task.Frame = 0; return; }
        if ((task.U32(0x40) & 0x20000u) == 0) task.BuildOrder = ++_buildSequence;
        task.Set32(0x40, (task.U32(0x40) & ~0x100000u) | 0x20000u);
        task.Frame = frame; Host.Drew(task);
    }

    private long _buildSequence;
    /// <summary>The kernel's rotating picture slots 8001f530 takes from: the campaign's (<see cref="XenoWorld.PictureSlots"/>,
    /// set by the field and battle hosts); a standalone interpreter starts its own at the image's 0.</summary>
    public RotatingPictureSlots PictureSlots = new();
    /// <summary>The VRAM writes the frame build queued (800251c8), applied after the frame's VSync (80025044) and before its
    /// DrawOTag (800bea34, 800bea40): the frame draws the parts it built over their own pictures, and the effects' MoveImage
    /// calls of the next frame (its update list) see them.</summary>
    private readonly List<Xeno.Disc.SpriteUpload> _queuedVram = new();
    /// <summary>ClearImage (80044764) of a rectangle to black on the battle's one VRAM; null = no VRAM kept (headless).</summary>
    public Action<int, int, int, int>? ClearVram;
    /// <summary>Frame builds made, and VRAM writes they queued.</summary>
    public int FrameBuilds { get; private set; }
    public int FrameVramWrites { get; private set; }

    private void FlushQueuedVram()
    {
        foreach (var write in _queuedVram)
        {
            FrameVramWrites++;
            if (write.Words is { } words) UploadVram?.Invoke(write.X, write.Y, write.Width, write.Height, words);
            else ClearVram?.Invoke(write.X, write.Y, write.Width, write.Height);
        }
        _queuedVram.Clear();
    }

    /// <summary>The battle frame's build step: 8001d468 builds every queued sprite (+40 bit 17) in the order it was queued
    /// (800be8bc), and the writes it queued reach VRAM (80025044) before the frame is drawn.</summary>
    private void BuildFrames()
    {
        foreach (var task in Tasks.Where(t => (t.U32(0x40) & 0x20000u) != 0).OrderBy(t => t.BuildOrder).ToArray()) Compose(task);
        FlushQueuedVram();
    }

    /// <summary>8001d468 for one queued sprite (+40 bit 17), as the field's sprite step runs it for its actors' objects
    /// (800752c8 -> 80075318 before the draw pass); the pictures it queues for VRAM are written at once.</summary>
    public void BuildFrame(BattleEffectTask task)
    {
        if ((task.U32(0x40) & 0x20000u) == 0) return;
        Compose(task);
        FlushQueuedVram();
    }

    /// <summary>8001d468 for a queued sprite (+40 bit 17): frame 0 clears the part count (+40 bits 2..7); otherwise 8001dae8
    /// clears bits 17 and 19 and, for a frame of its set, builds the parts (object +30) through the set record +24 (picture
    /// origin, CLUT), +36 = the frame's header byte 3 and +38 = byte 1 scaled by +2c, the part count, and with +3c bit 30
    /// (cleared) the palettes of variant +3c bits 20..23; a packed set's pictures are queued for VRAM.</summary>
    private void Compose(BattleEffectTask task)
    {
        uint word40 = task.U32(0x40) & ~0x20000u;
        int frame = task.Frame;
        if (frame == 0 || (task.U32(0x3c) & 3) != 1) { task.Set32(0x40, word40 & ~0xfcu); return; }
        task.Set32(0x40, word40 & ~0x80000u);
        if (task.FrameSet is not { } set) return;
        // 8001d8b8: a travelling object (+a8 bit 0) takes a sheet piece's page from its travel record's page table (+7c +18:
        // entry 0 the picture origin, then the table's pages), when it has one.
        Dictionary<int, (int X, int Y)>? pages = null;
        if (task.Travelling && task.Pages is { } table)
        {
            pages = new() { [0] = task.Place.Origin };
            for (int entry = 0; entry < table.Length; entry++) pages[entry + 1] = table[entry];
        }
        uint mode = task.U32(0x3c); bool palettes = frame <= set.FrameCount && (mode & 0x40000000u) != 0;
        if (frame > (set.U16(set.FrameTable) & 0x1ff)) return;
        if ((mode & 0x40000000u) != 0) task.Set32(0x3c, mode & ~0x40000000u);
        var place = task.Place; var origin = place.Origin;
        // 8001dc74: a packed frame of drawing type 0eh is placed by 8001f530 instead (the record keeps its origin).
        if (((word40 >> 13) & 0xf) == 0xe && !set.SheetPictures && frame <= (set.U16(set.FrameTable) & 0x1ff))
            origin = PictureSlots.Take(set.U8(set.FrameTable + set.U16(set.FrameTable + frame * 2) + 4));
        int count = set.BuildParts(frame, task.Parts, new Xeno.Disc.SpritePlace(origin, place.Clut), task.U8(0x3c) >> 5, task.U32(0x28), task.S16(0x2c),
            palettes, (int)((mode >> 20) & 0xf), pages, _queuedVram, out int height, out int extent, task.MakeSubgroupTable);
        task.Set16(0x36, height); task.Set16(0x38, extent);
        task.PartsBuilt = true;
        task.PartsRevision++;
        task.Set32(0x40, (task.U32(0x40) & ~0xfcu) | (uint)(count & 0x3f) << 2);
        FrameBuilds++;
    }

    /// <summary>80022d44: the view-table entry at the task's index: frame (low nine bits) and mirror (200h -> +ac bit 3,
    /// +3c bit 3 = +ac bit 3 xor bit 2).</summary>
    internal void ViewFrame(BattleEffectTask task)
    {
        int index = (int)((task.VmWord >> 11) & 0x3f), entry = task.Code[task.ViewTable + index * 2] | task.Code[task.ViewTable + index * 2 + 1] << 8;
        uint speed = (entry & 0x200) != 0 ? task.SpeedWord | 8u : task.SpeedWord & ~8u; task.SpeedWord = speed;
        uint mode = task.U32(0x3c) & ~8u; mode |= (((speed >> 3) ^ (speed >> 2)) & 1u) << 3; task.Set32(0x3c, mode);
        SetFrame(task, entry & 0x1ff);
    }

    // ---- shared operand access -------------------------------------------------------------------------------------

    internal static int S16(byte[] code, int at) => (short)(code[at] | code[at + 1] << 8);
    /// <summary>8001fba4: the address of a local operand byte: bit 7 = window +88 + (b &amp; 7f) in the bank, else the local
    /// stack +8e + (+8c + (s8)b) in the record.</summary>
    internal static (bool Local, int Address) Local(BattleEffectTask task, int selector)
    {
        if ((selector & 0x80) != 0) return (false, task.Window + (selector & 0x7f));
        int address = 0x8e + task.LocalStack + (sbyte)selector;
        if (address < 0 || address >= BattleEffectTask.RecordSize) throw new BattleEffectException($"Battle effect task {task.Name}: local {selector:x2} with stack byte {task.LocalStack} lies outside the task record.");
        return (true, address);
    }
    internal static void WriteLocal(BattleEffectTask task, (bool Local, int Address) at, int value) { if (at.Local) task.Record[at.Address] = (byte)value; else task.Code[at.Address] = (byte)value; }
    internal static byte ReadLocal(BattleEffectTask task, (bool Local, int Address) at) => at.Local ? task.Record[at.Address] : task.Code[at.Address];

    /// <summary>80023290(object, n), the kernel blend routine (ba, and the field's fe 5e on an actor's drawn object): blend
    /// mode +3c bits 5..7 = n &amp; 7, +2b bit 1 = (n &amp; 7) != 0; a drawing of type 8 or 9 (+40 bits 13..16) steps the
    /// mode down by one (when not 0). Returns whether the drawing applies it (8001f6b0, every other type).</summary>
    public static bool Blend(BattleEffectTask task, int n)
    {
        n &= 7; uint mode = (task.U32(0x3c) & ~0xe0u) | (uint)n << 5; task.Set32(0x3c, mode);
        task.Set8(0x2b, n != 0 ? task.U8(0x2b) | 2 : task.U8(0x2b) & 0xfd);
        int drawing = (int)((task.U32(0x40) >> 13) & 0xf);
        if (drawing is not (8 or 9)) return true;
        int bits = (int)((mode >> 5) & 7); if (bits != 0) task.Set32(0x3c, (mode & ~0xe0u) | (uint)((bits - 1) & 7) << 5);
        return false;
    }
}
