// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Xeno.Battle;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Stages;

public sealed partial class PortableFieldStage
{
    private BattleEffectVm? _spriteVm;
    private BattleEffectVm SpriteVm => _spriteVm ??= new BattleEffectVm(new SpriteObjects(this))
    {
        OverlayStep = false,
        KernelStepCallerDuration = 0xff,
        FrameSkip = 1,
        Arctangent = _arctangent,
        PictureSlots = _world.PictureSlots,
        UploadVram = (x, y, w, h, words) => Vram.Write(x, y, w, h, words),
    };
    private readonly Dictionary<int, BattleEffectTask> _spriteTasks = new();
    private readonly Dictionary<BattleEffectTask, int> _spriteActors = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<int> _spritesDrew = new();
    private readonly Dictionary<int, string> _shownFrames = new();
    private readonly Dictionary<int, float> _spriteHeadings = new();
    private readonly Dictionary<int, bool> _framedSprites = new();

    /// <summary>The part shift (+40 bits 8..12) and scale (+2c) a field actor's sprite object is drawn with.</summary>
    private const int SpriteShift = 3, SpriteScale = 0xc00;

    /// <summary>One sprite pixel in engine units: a part's corners are shifted by <see cref="SpriteShift"/> and scaled by
    /// <see cref="SpriteScale"/> (8001e3d8) through the view, whose rotation the field's world scale also scales the scene's
    /// geometry by (800afac4, <see cref="FieldCamera.WorldScale"/>); 64 source units are one engine unit.</summary>
    private float SpritePixelSize => (SpriteScale << SpriteShift) / (64f * Math.Max(1, State.Camera.WorldScale));

    private void SetUpSpriteTask(int actor, in FieldSpriteSetup setup, SpriteBank bank, FieldSpritePlacement placement)
    {
        var state = Actor(actor);
        Array.Clear(state.Model);
        var task = new BattleEffectTask(state.Model) { Name = $"field actor {actor}", Primary = bank, Code = bank.Data };
        task.Initialize();
        task.Animations = animation => animation >= 0
            ? (bank.Data, bank.AnimationHeader(animation))
            : task.Alternate is { } alternate
                ? (alternate.Data, alternate.AnimationHeader(~animation))
                : (bank.Data, bank.AnimationHeader(0));
        task.AliasTable = bank.AnimationTable + ((bank.U16(bank.AnimationTable) & 0x3f) + 1) * 2;
        task.SetOrigin = placement.Origin;
        task.SetRecord.Clut = placement.Clut;
        task.Set32(0x3c, (task.U32(0x3c) & ~0xf00000u) | (uint)(placement.Variant & 0xf) << 20);
        task.Set16(0x2c, 0x1000);
        task.SetObject16(6, 0x1000);
        task.SetObject16(8, 0x1000);
        task.SetObject16(0xa, 0x1000);
        task.Set32(0x3c, (task.U32(0x3c) & ~3u) | 1u);
        task.Set32(0x40, task.U32(0x40) & 0xfffe1fffu);
        task.Travel = new byte[BattleEffectTask.TravelSize];
        task.VmWord |= 1u;
        _spriteTasks[actor] = task;
        _spriteActors[task] = actor;
        task.Set32(0x3c, task.U32(0x3c) | 0x40000000u);
        SpriteVm.StartAnimation(task, 0);
        task.Set32(0x40, (task.U32(0x40) & ~0x1f00u) | (uint)SpriteShift << 8);
        task.Set16(0x2c, SpriteScale);
        task.Set16(0x82, 0x2000);
        var at = ActorPosition(actor);
        task.Set32(0, at.X);
        task.Set32(4, at.Y);
        task.Set32(8, at.Z);
        task.Set32(0xc, 0);
        task.Set32(0x10, 0);
        task.Set32(0x14, 0);
        task.Set32(0x1c, 0x10000);
        task.Set16(0x84, at.Y >> 16);
        if (setup.ClutBank != 0)
        {
            state.Height = 0x40;
        }
        else
        {
            int animations = bank.AnimationTable, frames = bank.FrameTable;
            long first = animations + bank.LoadedU16(animations + 2);
            int frame = bank.LoadedByte(first + 4 + bank.LoadedU16(first + 4));
            int index = frame != 0 ? frame - 1 : 0;
            if (bank.LoadedU16(frames + index * 2) < index) index = 0;
            long bounds = frames + bank.LoadedU16(frames + 2 + index * 2);
            state.Height = (ushort)(bank.LoadedByte(bounds + 3) * 2);
        }
        SpriteVm.StartAnimation(task, 0);
        SpriteVm.SetHeading(task, 0);
        task.SetTravel16(0x14, actor);
        task.Cycle = _ =>
        {
            if ((uint)actor < (uint)_interpreter.Entities.Length)
                _interpreter.Entities[actor].Flags4 |= 0x10000;
        };
        if (setup.Mode == 0)
        {
            SpriteVm.Tick(task);
            if (task.TravelU16(0xc) == 0xff && (uint)actor < (uint)_interpreter.Entities.Length)
            {
                state.WalkAnimation = 0xff;
                _interpreter.Entities[actor].Flags4 |= 0x1000000;
                var now = ActorPosition(actor);
                task.Set32(0, now.X);
                task.Set32(4, now.Y);
                task.Set32(8, now.Z);
            }
        }
        _spritesDrew.Add(actor);
        _shownFrames.Remove(actor); _spriteHeadings.Remove(actor);
        PresentSprites();
    }

    private int OverlayByte(uint address)
    {
        long at = (long)address - 0x8006faf0;
        return at >= 0 && at < _overlay.Length ? _overlay[at] : 0;
    }

    private bool AnimateSprite(int actor)
    {
        uint flags4 = (uint)actor < (uint)_interpreter.Entities.Length ? _interpreter.Entities[actor].Flags4 : 0;
        int animation = (short)Actor(actor).Animation;
        if (animation == 0xff) animation = 0;
        if ((flags4 & 0x2000) != 0)
        {
            var entity = _interpreter.Entities[actor];
            int slot = (int)(entity.Flags12C >> 13) & 7;
            int rig = animation < 0x10 ? OverlayByte(0x800adfb8u + (uint)animation) : animation - 0x10;
            if (GearRigs.Has(slot)) StartRigAnimation(slot, rig);
            _interpreter.Rigs.Animation[slot] = rig;
            return true;
        }
        if (!_spriteTasks.TryGetValue(actor, out var task)) return false;
        if ((flags4 & 0x1000000) == 0) SpriteVm.StartAnimation(task, animation);
        return true;
    }

    public void ObjectFacing(int actor, int facing, bool model)
    {
        if (!_spriteTasks.TryGetValue(actor, out var task)) return;
        if (model) SpriteVm.SetHeading(task, facing);
        else SpriteVm.Direction(task, (short)(State.Camera.DrawnViewHeading + facing));
    }

    private void SpriteFrame()
    {
        if (State.Control.DrawHeld) return;
        if (_spriteVm != null && _spriteVm.Tasks.Count > 0) _spriteVm.Frame();
        foreach (var (actor, task) in _spriteTasks)
        {
            if ((uint)actor >= (uint)_interpreter.Entities.Length) continue;
            var entity = _interpreter.Entities[actor];
            bool run = (entity.ObjectFlags & 0x60) == 0x40
                ? (entity.Flags4 & 0x600) != 0x200 && (entity.Flags4 & 0x1000) == 0 && (entity.Flags0 & 1) == 0
                : (entity.Flags4 & 0x1000000) != 0;
            if (run) SpriteVm.Tick(task);
        }
        PresentSprites();
    }

    private void PresentSprites()
    {
        foreach (var (actor, task) in _spriteTasks)
        {
            bool framed = task.Frame != 0 && !BehindNearLimit(actor);
            if (_framedSprites.GetValueOrDefault(actor, true) == framed) continue;
            _framedSprites[actor] = framed;
            string id = Id(actor);
            if (_mount.Field.HasActor(id))
                _mount.Field.SetCharacterVisibility(id, framed);
        }
        float? heading = FaceSpritesToView();
        foreach (int actor in _spritesDrew)
        {
            if (!_spriteTasks.TryGetValue(actor, out var task) || task.Frame == 0) continue;
            string clip = $"frame.{task.Frame}{((task.U32(0x3c) & 8) != 0 ? ".m" : "")}";
            string id = Id(actor);
            if (!_mount.Field.HasActor(id)) { _shownFrames[actor] = clip; continue; }
            if (_shownFrames.GetValueOrDefault(actor) == clip) continue;
            if (heading is { } turn && _spriteHeadings.GetValueOrDefault(actor, float.NaN) != turn) { _mount.Field.SetActorHeading(id, turn); _spriteHeadings[actor] = turn; }
            _mount.Field.SetActorAnimation(id, clip);
            _shownFrames[actor] = clip;
        }
        _spritesDrew.Clear();
    }

    /// <summary>The actor draw pass (80075b44) projects each sprite actor's point (0, -2 * trunc(pitch / 3), 0), pitch the
    /// s16 at 800af9fc, through the view composed with the actor's model matrix (80075c78..80075e4c, RTPS) and draws
    /// nothing for it this frame when the GTE's FLAG has its error bit (80075ec4..80075ecc): among others when the point
    /// lies no further in front of the eye than half the projection distance H, or behind it.</summary>
    private bool BehindNearLimit(int actor)
    {
        if (!Positions.TryGetValue(actor, out var p)) return false;
        var cam = State.Camera;
        int h = cam.Projection > 0 ? cam.Projection : (cam.Distance > 0 ? cam.Distance : 0x1a0);
        var (eye, target) = cam.ViewTaken ? (cam.ViewEye, cam.ViewTarget) : (cam.EyeDrawn, cam.TargetDrawn);
        // Before the field's first camera frame there is no view to project through.
        if (eye.Equals(target)) return false;
        var view = cam.ViewMatrix(eye, target);
        var a = Actor(actor);
        var model = FieldProjection.ActorMatrix(a, p, a.ScaleX, a.ScaleY, a.ScaleZ);
        return FieldProjection.SpritePassClipped(view, model, (short)cam.Pitch, h);
    }

    /// <summary>
    /// The frame a sprite task chooses is already drawn for the view (its .m twin mirrored, +3c bit 3), so the engine's
    /// heading mirror must add nothing. The engine mirrors a camera-facing sprite whose heading lies at or past 22.5
    /// degrees to the right of its camera (view bucket &gt; 0), measured against the camera it presents when the heading
    /// is set; it takes the camera this frame sets later. The heading kept is the one farthest from mirrored for both
    /// cameras (each allows 202.5 degrees, so they always share some), and every sprite actor is turned to it.
    /// </summary>
    private float? FaceSpritesToView()
    {
        if (_mount.Field.GetCameraView() is not { } shown) return null;
        var frames = new List<(Vector3 Right, Vector3 Back)>(2) { (shown.Right, shown.Forward) };
        var sight = _mount.Field.CameraTarget - _mount.Field.CameraEye;
        float across = MathF.Sqrt(sight.X * sight.X + sight.Z * sight.Z);
        // The camera the frame sets: looking along the sight line, its right axis reflected by the mirrored view.
        if (across > 1e-6f) frames.Add((new Vector3(sight.Z, 0, -sight.X) / across, new Vector3(-sight.X, 0, -sight.Z) / across));
        float best = float.NaN, bestMargin = float.NegativeInfinity;
        for (int step = 0; step < 64; step++)
        {
            float candidate = step * MathF.Tau / 64 - MathF.PI;
            var toward = new Vector3(MathF.Sin(candidate), 0, MathF.Cos(candidate));
            float margin = float.PositiveInfinity;
            foreach (var (right, back) in frames)
            {
                float angle = MathF.Atan2(Vector3.Dot(toward, right), Vector3.Dot(toward, back));
                margin = MathF.Min(margin, MathF.Min(angle + MathF.PI, MathF.PI / 8 - angle));
            }
            if (margin > bestMargin) { bestMargin = margin; best = candidate; }
        }
        foreach (int actor in _spriteTasks.Keys)
        {
            string id = Id(actor);
            if (!_mount.Field.HasActor(id) || _spriteHeadings.GetValueOrDefault(actor, float.NaN) == best) continue;
            _mount.Field.SetActorHeading(id, best); _spriteHeadings[actor] = best;
        }
        return best;
    }

    private sealed class SpriteObjects(PortableFieldStage host) : BattleEffectHostBase(host._world.NextRandom)
    {
        public override void Drew(BattleEffectTask task) { if (host._spriteActors.TryGetValue(task, out int actor)) host._spritesDrew.Add(actor); }
    }
}
