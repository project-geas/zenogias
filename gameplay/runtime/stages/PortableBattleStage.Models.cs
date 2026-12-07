// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Wol.Engine.Imaging;
using Wol.Engine.World;
using Xeno.Battle;
using Xeno.Disc;

namespace Xeno.Stages;

/// <summary>
/// Effect tasks that draw a model (+3c mode 2: drawing types 2, 7 and 15, 80025718 / 800257f0) with the TMD f3 / f5 / f6
/// gave them: the first TMD object (<see cref="PsxTmd"/>) or field model block as one model, its textures read from the
/// battle's one VRAM and kept live with the arena's pictures (<see cref="PortableVramPictures"/>); the packets take the
/// task's semi-transparency rate ((+3c &gt;&gt; 5) &amp; 7) - 1 as 800b1720 builds them. Each frame the model's actor
/// shows the task's place and the object matrix +0c the frame's model draw keeps (80022038: RotMatrix of the object angles
/// +00..+04 with rows or columns scaled by +06 / +08 / +0a, 4096 = 1, and the motion scale +3a), and an untextured
/// polygon's packet colours as the frame built them.
/// </summary>
public sealed partial class PortableBattleStage
{
    private readonly record struct EffectModelKey(byte[] Bank, int At, int Rate, bool Scaled);
    private sealed record EffectModelPackets(TmdObject Model, MeshGroup[] Groups, byte[] Prepared, Vector4[]?[] Colours);
    private readonly Dictionary<EffectModelKey, int> _effectModels = new();
    private readonly Dictionary<int, EffectModelPackets> _effectModelPackets = new();
    private readonly Dictionary<BattleEffectTask, (string Id, int Model)> _modelActors = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, Stack<string>> _modelActorPool = new();
    private readonly List<BattleEffectTask> _retiredModels = new();
    private int _modelActorSeq;

    private static bool DrawsModel(BattleEffectTask task) =>
        !task.Released && task.Model != null && (task.U32(0x3c) & 3) == 2 && task.DrawRoutine == 0
        && ((task.U32(0x40) >> 13) & 0xf) is 2 or 7 or 15;

    /// <summary>The stage model of a task's model at its rate (built once per bank offset and rate).</summary>
    private int EffectModel(BattleEffectTask task, int rate)
    {
        // A TMD whose first object f3 scaled in its bank (800b1ea0 marks word +18 bit 8000h) is built again from the scaled vertices.
        bool scaled = task.ModelKind == SpriteModelKind.Tmd && (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(task.Model!.AsSpan(task.ModelAt + 0xc + 0x18)) & 0x8000) != 0;
        var key = new EffectModelKey(task.Model!, task.ModelAt, rate, scaled);
        if (_effectModels.TryGetValue(key, out int index)) return index;
        FieldModel model;
        TmdObject? packetModel = null;
        switch (task.ModelKind)
        {
            case SpriteModelKind.Tmd:
            {
                var tmd = PsxTmd.Decode(task.Model!, task.ModelAt);
                packetModel = tmd[0];
                model = PsxTmd.ToFieldModel(tmd[0], rate < 0 ? null : rate, out _);
                break;
            }
            // f5 / f6: the one field / sprite-model decoder (a standalone block, or a whole model from its count word).
            case SpriteModelKind.FieldModelBlock: model = FieldModelDecoder.Decode(task.Model![task.ModelAt..], singleBlock: true); break;
            default: model = FieldModelDecoder.Decode(task.Model![(task.ModelAt - 0x10)..]); break;
        }
        // The arena's picture set over the battle's VRAM: its pictures are re-read when the VRAM under them is written.
        var pictures = _arena.Textures;
        int known = pictures.Order.Count;
        var mesh = FieldModelMeshes.Build(model, pictures);
        var textures = new Dictionary<string, RasterImage>(StringComparer.Ordinal);
        foreach (var group in mesh.Blocks.SelectMany(b => b.Groups))
        {
            if (string.IsNullOrEmpty(group.Texture) || textures.ContainsKey(group.Texture)) continue;
            var picture = pictures.Render(group.Texture);
            textures[group.Texture] = new RasterImage(picture.Width, picture.Height, RasterFormat.Rgba8, picture.Pixels);
        }
        index = _mount.Field.LoadedModels;
        if (!_mount.Field.LoadModels(PortableFieldDiscDocument.BuildModels([mesh], null), textures) || _mount.Field.LoadedModels != index + 1)
            throw new InvalidOperationException($"The effect model of task {task.Name} (model at 0x{task.ModelAt:x}) did not load.");
        if (packetModel != null)
        {
            var groups = mesh.Blocks.SelectMany(b => b.Groups).ToArray();
            _effectModelPackets[index] = new(packetModel, groups, BattleModelPackets.Prepared(packetModel),
                groups.Select(g => g.Texture == "" && g.PacketCorners.Count != 0 ? new Vector4[g.VertexCount] : null).ToArray());
        }
        return _effectModels[key] = index;
    }

    private void RetireModel(BattleEffectTask task)
    {
        if (!_modelActors.Remove(task, out var entry)) return;
        _mount.Field.SetActorVisible(entry.Id, false);
        _mount.Field.SetModelVertexColours(entry.Id, null);
        if (!_modelActorPool.TryGetValue(entry.Model, out var pool)) _modelActorPool[entry.Model] = pool = new Stack<string>();
        pool.Push(entry.Id);
    }

    /// <summary>Once per battle frame: every model task shows its model, place and object matrix; an actor whose task left
    /// the list or stopped drawing a model is freed.</summary>
    private void SyncEffectModels()
    {
        var tasks = Playback.Vm.Tasks;
        _retiredModels.Clear();
        foreach (var (task, _) in _modelActors)
            if (!DrawsModel(task) || !tasks.Contains(task)) _retiredModels.Add(task);
        foreach (var task in _retiredModels) RetireModel(task);

        int buffer = Playback.Vm.DrawBuffer;
        foreach (var task in tasks)
        {
            if (!DrawsModel(task)) continue;
            int type = (int)((task.U32(0x40) >> 13) & 0xf);
            int bits = (int)((task.U32(0x3c) >> 5) & 7);
            int model = EffectModel(task, bits == 0 ? -1 : (bits - 1) & 3);
            var place = WorldPlace(task);
            if (_modelActors.TryGetValue(task, out var entry) && entry.Model != model) { RetireModel(task); entry = default; }
            if (entry.Id == null)
            {
                if (_modelActorPool.TryGetValue(model, out var pool) && pool.Count > 0) entry = (pool.Pop(), model);
                else
                {
                    entry = ($"fxm_{++_modelActorSeq}", model);
                    if (!_mount.Field.AddActor(entry.Id, model, place)) throw new InvalidOperationException($"Effect model actor {entry.Id} cannot take model {model}.");
                    // 800257b0..800257d8: the model is drawn through 8002c700, filing each primitive by its average depth.
                    _mount.Field.SetModelOrder(entry.Id, PortableModelOrder.Average, null);
                }
                _modelActors[task] = entry;
            }
            if (_effectModelPackets.TryGetValue(model, out var packets))
            {
                byte[] colours = task.PacketColours[buffer] ?? packets.Prepared;
                bool litUntextured = packets.Model.Primitives.Any(p => p.Kind == TmdPrimitiveKind.Polygon && !p.Textured && p.Lit);
                bool knownLighting = type == 7 && task.PacketColours[buffer] != null && !task.PacketLightsUnknown[buffer];
                // Type 7 keeps the preceding GTE light registers, and a lit untextured type 2 / 15 draw is lit by the GTE:
                // those keep the model's own shading; otherwise an untextured polygon shows the packet colours.
                if (!(type == 7 && task.PacketLightsUnknown[buffer]) && !(litUntextured && !knownLighting)
                    && packets.Groups.Any(g => g.Texture == "" && g.PacketCorners.Count != 0))
                {
                    for (int surface = 0; surface < packets.Groups.Length; surface++)
                    {
                        if (packets.Colours[surface] is not { } row) continue;
                        var mapping = packets.Groups[surface].PacketCorners;
                        for (int vertex = 0; vertex < row.Length; vertex++)
                        {
                            var source = mapping[vertex];
                            int offset = source.Primitive * BattleModelPackets.Stride + source.Corner * 3;
                            float gain = (float)(source.Gain / 255.0);
                            row[vertex] = new Vector4(colours[offset] * gain, colours[offset + 1] * gain, colours[offset + 2] * gain, 1);
                        }
                    }
                    if (!_mount.Field.SetModelVertexColours(entry.Id, packets.Colours, unshaded: true))
                        throw new InvalidOperationException($"Effect model actor {entry.Id} cannot take its packet colours.");
                }
            }
            // The object's matrix +0c as the frame's model draw keeps it (80022038); y down to the engine's y up. Rows are the
            // images of the axes.
            var m = BattleEffectVm.ObjectMatrix(task);
            var basis = new Matrix4x4(
                m.M11 / 4096f, -m.M21 / 4096f, m.M31 / 4096f, 0f,
                -m.M12 / 4096f, m.M22 / 4096f, -m.M32 / 4096f, 0f,
                m.M13 / 4096f, -m.M23 / 4096f, m.M33 / 4096f, 0f,
                0f, 0f, 0f, 1f);
            _mount.Field.SetActorBasisTransform(entry.Id, place, basis);
            _mount.Field.SetActorVisible(entry.Id, true);
        }
    }
}
