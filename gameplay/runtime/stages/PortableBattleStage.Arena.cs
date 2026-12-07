// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using Wol.Engine.Imaging;
using Xeno.Battle;

namespace Xeno.Stages;

/// <summary>
/// The arena as the battle draws it each frame: its objects and backdrop layers hide while 800c372c is set (effect sub
/// 12 / 14), and the scene clears to the colour retail last wrote to the two draw environments (800d2d40 / 800d2d48, set
/// by 800b81a0 and moved by the arena tint 800a6884).
/// </summary>
public sealed partial class PortableBattleStage
{
    private bool _arenaShownHidden;
    private Rgba32? _shownClear;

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
    }

    /// <summary>The colour a <see cref="BattleClearColour"/> stands for: the arena's own (the scene's black clear), an
    /// explicit one, or a copy the arena tint saved.</summary>
    private static Rgba32 ClearColour(BattleClearColour clear)
    {
        if (clear.Source is { } source) return ClearColour(source);
        return clear.IsArena ? new Rgba32(0, 0, 0, 255) : new Rgba32((byte)clear.Red, (byte)clear.Green, (byte)clear.Blue, 255);
    }
}
