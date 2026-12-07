// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Imaging;
using Wol.Engine.World;
using Xeno.Battle;
using Xeno.Combat;
using Xeno.Disc;
using Xeno.Ui;

namespace Xeno.Stages;

public sealed partial class PortableBattleStage
{
    private void OnBattleInterface(BattleAction action)
    {
        if (_hud.Labels is not { } labels) return;
        switch (action.Kind)
        {
            case BattleActionKind.ShowName:
                if (action.Label is >= 1 and < BattleHudLabels.Count)
                    labels.Show(action.Label);
                break;
            case BattleActionKind.HideName:
                if (action.Label is >= 1 and < BattleHudLabels.Count)
                    labels.Hide(action.Label);
                break;
        }
    }

    /// <summary>A task's place in engine units; a camera-space drawing (+3c bit 24, drawn without the view transform) is
    /// taken back through the frame's view (inverse of 8004fbb8: Rᵀ(p - T)).</summary>
    private Vector3 WorldPlace(BattleEffectTask task)
    {
        float x = task.S32(0) / 65536f, y = task.S32(4) / 65536f, z = task.S32(8) / 65536f;
        if ((task.U32(0x3c) & 0x01000000u) != 0)
        {
            var cam = Playback.Camera; var v = cam.View(); var shake = cam.ShakeOffset;
            float px = x - v.TX - shake.X, py = y - v.TY - shake.Y, pz = z - v.TZ - shake.Z;
            static float R(short m) => m / 4096f;
            float wx = R(v.M11) * px + R(v.M21) * py + R(v.M31) * pz, wy = R(v.M12) * px + R(v.M22) * py + R(v.M32) * pz, wz = R(v.M13) * px + R(v.M23) * py + R(v.M33) * pz;
            x = wx; y = wy; z = wz;
        }
        return new Vector3(x / 64f, -y / 64f, z / 64f);
    }
}
