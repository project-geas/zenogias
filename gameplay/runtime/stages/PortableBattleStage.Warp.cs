// SPDX-License-Identifier: AGPL-3.0-only
using Wol.Engine.Imaging;
using Wol.Engine.Display;

namespace Xeno.Stages;

/// <summary>
/// The screen warp (c3 54, module 6) holds the battle frame while its own VSync loop runs (<see cref="Xeno.Battle.BattleEffectVm.HoldFrame"/>,
/// one blank per frame), on a layer above everything, the battle's interface included, over its black clear. Retail draws
/// the warp's triangles from a copy of the frame on screen (VRAM 2c0h, 100h). The portable host has no display capture, so
/// no copy is made (<see cref="Xeno.Battle.BattleEffectVm.CaptureDisplay"/> stays unset) and the layer shows the black
/// clear alone until the loop ends.
/// </summary>
public sealed partial class PortableBattleStage
{
    private const string WarpLayer = "battle_warp";
    private bool _warpShown;

    /// <summary>The blanks the next frame lasts: one while the screen warp holds the battle frame.</summary>
    private double FrameVblanks => Playback.Vm.ScreenWarp != null ? 1 : Clock.FrameVblanks;

    /// <summary>One held battle frame: the warp's tick and its layer.</summary>
    private void HoldWarpFrame()
    {
        Playback.Vm.HoldFrame();
        if (_warpShown) return;
        var layer = new OverlayLayer { VirtualWidth = 320, VirtualHeight = 224, Order = 1000 };
        layer.Pin(OverlayPin.Center);
        layer.Rect(0, 0, 320, 224, new Rgba32(0, 0, 0, 255));
        _mount.EffectsOverlay.SetLayer(WarpLayer, layer);
        _warpShown = true;
    }

    /// <summary>The warp layer leaves the screen when the battle frame goes on.</summary>
    private void EndWarp()
    {
        if (!_warpShown) return;
        _mount.EffectsOverlay.ClearLayer(WarpLayer);
        _warpShown = false;
    }
}
