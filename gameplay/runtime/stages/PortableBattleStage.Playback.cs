// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Battle;
using Xeno.Disc;

namespace Xeno.Stages;

/// <summary>
/// The action playback's engine side: the sprites' sound sets through the one sound service (80039e60 PlaySetSound,
/// 80039db8 PlayReservedSetSound; b0 the resident battle set; a party attack's bundle set registered by the action driver
/// as the attack starts, 800bf354 -&gt; 800c0fac, and released at the action's end, 800bf3a4 -&gt; 800c1140; the voice bank,
/// 800b8b68), the Gears' sounds and bundle sets, and the battle's one VRAM: the frame builds' writes (8001dae8 queue,
/// applied by 80025044), sprite program fc's uploads, MoveImage (8004495c), the ability pictures (800b7e10..800b7e44), and
/// the common bank's pictures (801e6dc8, again on effect sub 37).
/// </summary>
public sealed partial class PortableBattleStage
{
    private static readonly object SoundResident = new();

    private void WirePlayback(XenoDisc disc)
    {
        Playback.Vm.UploadVram = (x, y, width, height, words) => Vram.Write(x, y, width, height, words);
        Playback.Vm.ClearVram = (x, y, width, height) => Vram.Fill(x, y, width, height, 0, 0, 0);
        Playback.Vm.StoreVram = (x, y, width, height) => Vram.Read(x, y, width, height);
        // c3 54 copies the frame on screen into VRAM (2c0h, 100h).
        Playback.Vm.CaptureDisplay = CaptureDisplay;
        Playback.LoadAbilityPictures = ability =>
        {
            var file = disc.DirectoryFile(BattleEffectBanks.AbilityDirectory, ability * 2 + 0x21);
            if (file.Length > 0x10) FieldVram.UploadStream(Vram, file);
        };
        Playback.ReloadResidentPictures = () => BattleEffectBanks.UploadCommonPictures(disc, Vram);
        // The initial common-bank loader (801e6dc8) makes the same uploads before the first battle frame.
        Playback.ReloadResidentPictures();

        if (_sound is not { } sound) return;
        object? bundle = null; int bundleIdentifier = -1;
        Playback.RegisterBundle = slot =>
        {
            var parts = ResourceContainer.Split(disc.DirectoryFile(BattleEffectBanks.PartyDirectory, BattleEffectBanks.PartyAttackFile(Encounter.State[slot].Character.Id)));
            bundleIdentifier = sound.LoadBattleBundle(parts); bundle = new object();
            return bundle;
        };
        // 800c0fac on the cast ability's resource: its sound set when it carries one from part 3 on.
        Playback.RegisterAbilitySounds = ability =>
        {
            var parts = ResourceContainer.Split(disc.DirectoryFile(BattleEffectBanks.AbilityDirectory, ability * 2 + 0x20));
            bool sounds = false;
            for (int part = 3; part < parts.Length; part++) sounds |= parts[part].AsSpan().StartsWith("seds"u8);
            if (!sounds) return new object();
            bundleIdentifier = sound.LoadBattleBundle(parts); bundle = new object();
            return bundle;
        };
        Playback.MusicFade = sound.FadeMusic;
        Playback.ReleaseBundle = () => { sound.ReleaseBattleBundle(); bundle = null; bundleIdentifier = -1; };
        Playback.LoadVoiceBank = sound.LoadVoiceBank;
        Playback.LoadGearBank = sound.LoadGearBank;
        if (Playback.Gears is { } gears)
        {
            gears.ResidentSet = () => sound.BattleSetIdentifier;
            // 05 800ab33c..800ab368: the bundle's sound set (+b4 entry 1) is registered (80038428) unless it already is;
            // 06 -> 800b0060 unregisters it (8003852c).
            var bundleSets = new Dictionary<GearBundle, uint>();
            gears.BundlePresentation = (slot, gearBundle) =>
            {
                var drawing = gearBundle.Drawing;
                if (drawing.Length < 2 || drawing[1].Length == 0 || sound.HasSet(drawing[1])) return false;
                bundleSets[gearBundle] = sound.RegisterSet(drawing[1]).Handle;
                return true;
            };
            gears.BundleRelease = (slot, gearBundle) => { if (bundleSets.Remove(gearBundle, out uint handle)) sound.UnregisterSet(handle); };
            gears.Sounds = request =>
            {
                switch (request.Routine)
                {
                    case 0x80039e60: sound.PlaySetSound(request.Identifier, request.Sound); break;
                    case 0x8003a2e4: sound.SetSetSoundLevel(request.Identifier, request.Sound, request.Value); break;
                    case 0x8003a3b8: sound.SetSetSoundVolume(request.Identifier, request.Sound, request.Value, request.Ticks); break;
                    default: throw new InvalidOperationException($"Gear sound routine {request.Routine:x8} has no sound service call.");
                }
            };
        }
        Playback.Vm.CommonSounds = SoundResident;
        Playback.Sounds = (task, set, number, routine) =>
        {
            // A set the driver no longer holds (a bundle released at its action's end) plays nothing.
            int identifier = ReferenceEquals(set, SoundResident) ? sound.BattleSetIdentifier : ReferenceEquals(set, bundle) ? bundleIdentifier : -1;
            if (identifier < 0) return;
            if (routine == 0x8003a14c) sound.StopSetSound(identifier, number);
            else if (routine == 0x80039db8) sound.PlayReservedSetSound(identifier, number);
            else if (routine == 0x80039ec4) sound.PlaySetSoundOn(identifier, number & 0xff, number >> 8);
            else sound.PlaySetSound(identifier, number);
        };
    }
}
