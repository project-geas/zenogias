// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Globalization;
using Wol.Engine.Imaging;
using Wol.Engine.World;
using Xeno.Battle;

namespace Xeno.Stages;

/// <summary>
/// The arena as the battle draws it each frame: its objects and backdrop layers hide while 800c372c is set (effect sub
/// 12 / 14); the arena tint (<see cref="BattleArenaTint"/>) moves its colours; and the scene clears to the colour retail
/// last wrote to the two draw environments (800d2d40 / 800d2d48, set by 800b81a0 and moved by the arena tint 800a6884).
/// </summary>
public sealed partial class PortableBattleStage
{
    private bool _arenaShownHidden;
    private Rgba32? _shownClear;
    /// <summary>The arena's models (loaded first): the ones the tint moves.</summary>
    private int _arenaModelCount;
    private bool _tintPrepared;
    private (PortableGeometryTintTarget Target, int Weight, PortableGeometryTintOffset? Offset) _shownTint = (PortableGeometryTintTarget.Own, 0, null);

    private void PresentArena()
    {
        var vm = Playback.Vm;
        if (vm.ArenaHidden != _arenaShownHidden)
        {
            _arenaShownHidden = vm.ArenaHidden;
            foreach (var o in _arena.Objects)
                _mount.Field.SetActorVisible(o.Id.ToString(CultureInfo.InvariantCulture), !vm.ArenaHidden);
            // An arena has at most one layer of each kind (gradient, cloud plane, panorama), all shown while the arena is.
            for (int layer = 0; layer < _arena.Layers.Count; layer++)
                _mount.Field.SetBackgroundLayerEnabled(PortableFieldDiscDocument.ArenaLayerResource(layer), !vm.ArenaHidden);
        }
        var clear = ClearColour(vm.Clear);
        if (clear != _shownClear)
        {
            _mount.Field.SetScreenBackground(clear);
            _shownClear = clear;
        }
        PresentArenaTint(vm);
    }

    /// <summary>The tint's slot 0 (800a6ae8): mode A, kept weight B = 20h - level, s8 offsets C..E. Modes 0..3 rewrite the
    /// arena's palette words (80025d4c: target own / half / quarter / mean colour plus the offsets in 5-bit levels, read
    /// back through the 16-bit word, step floored by GPF, borrows into the next field), mode 4 scales them (80026f44), and
    /// every mode moves the background layers' 8-bit colours (800a6884: the same targets with the offsets &lt;&lt; 3). The
    /// engine's offset target carries both: texels in 32 packed levels, gradient bands in 8-bit units. The arena models'
    /// untextured primitives keep their colours.</summary>
    private void PresentArenaTint(BattleEffectVm vm)
    {
        var target = PortableGeometryTintTarget.Own; int weight = 0; PortableGeometryTintOffset? offset = null;
        var slot = vm.ArenaTint?.Slot ?? default;
        if (vm.ArenaTint != null && slot.Enabled && slot.A <= 4)
        {
            // 800a6884 extrapolates past the colour with a weight above 20h; the engine tint keeps at most 32/32.
            weight = 32 - Math.Min(32, slot.B);
            target = slot.A switch { 4 => PortableGeometryTintTarget.Black, 3 => PortableGeometryTintTarget.Grey, _ => PortableGeometryTintTarget.Own };
            offset = TintOffset(slot);
        }
        if ((target, weight, offset) == _shownTint) return;
        if (!_tintPrepared)
        {
            if (!_mount.Field.PrepareGeometryTint(_arenaModelCount, untextured: false)) throw new InvalidOperationException("Cannot prepare the arena tint.");
            _tintPrepared = true;
        }
        if (!_mount.Field.SetGeometryTintOffset(offset)) throw new InvalidOperationException($"Cannot set the arena tint target ({offset}).");
        if (!_mount.Field.SetGeometryTint(weight, 0, target, 32, packedBorrow: true)) throw new InvalidOperationException($"Cannot tint the arena ({target} {weight}).");
        _shownTint = (target, weight, offset);
    }

    /// <summary>A tint slot's offset target: base by mode (0..4: own, half, quarter, mean, black), offsets C..E &lt;&lt; 3 in
    /// 8-bit units.</summary>
    private static PortableGeometryTintOffset TintOffset((bool Enabled, int A, int B, int C, int D, int E) slot) =>
        new(Math.Min(slot.A, 4), (sbyte)slot.C << 3, (sbyte)slot.D << 3, (sbyte)slot.E << 3, 255, 255);

    /// <summary>The colour a <see cref="BattleClearColour"/> stands for: the arena's own (the scene's black clear), an
    /// explicit one, or 800a6884's tint of the copy it saved (the slot's target, kept weight B, offsets &lt;&lt; 3, clamped
    /// to 0..255).</summary>
    private static Rgba32 ClearColour(BattleClearColour clear)
    {
        if (clear.Source is { } source)
        {
            var colour = ClearColour(source); var slot = clear.Tint;
            return slot.Enabled && slot.A <= 4 ? TintOffset(slot).Apply(colour, Math.Min(32, slot.B)) : colour;
        }
        return clear.IsArena ? new Rgba32(0, 0, 0, 255) : new Rgba32((byte)clear.Red, (byte)clear.Green, (byte)clear.Blue, 255);
    }
}
