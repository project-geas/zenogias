// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.Generic;
using System;
using Xeno.Field;

namespace Xeno.Tests.FieldVm;

/// <summary>The dry run's host: the recording host with the disc's directory-4 files (as XenoFieldHost reads them) and the
/// field's Gear slots run by the one shared owner (<see cref="FieldGearRigs"/>), as the real host runs them.</summary>
internal sealed class DryRunHost : UnboundFieldHost, IFieldHost
{
    public required Func<int, byte[]> FieldFile { get; init; }
    public FieldGearRigs Rigs { get; }

    /// <summary>Each drawing in call order (the sprite table of the dry run): a field bank member, a party slot's bank, or the
    /// absent drawing (80076ac0 with party slot 0's bank, 8005a414).</summary>
    public readonly Dictionary<int, string> Drawn = new();
    public override void ActorSprite(int actor, in FieldSpriteSetup setup) { base.ActorSprite(actor, setup); Drawn[actor] = setup.ClutBank == 0 ? $"m{setup.BankMember}" : $"party{setup.VramSlot}"; }
    public override void PartyMemberSprite(int actor, int character, int slot, int clutBank = 1) { base.PartyMemberSprite(actor, character, slot, clutBank); Drawn[actor] = $"party{slot}"; }
    public override void AbsentPartyMember(int actor) { base.AbsentPartyMember(actor); Drawn[actor] = "party0"; }

    public DryRunHost(Xeno.Battling.BattlingArctangent arctangent, int party0, int party1, int party2) : base(party0, party1, party2)
    {
        Atan2 = arctangent.Atan2;
        Rigs = new FieldGearRigs(arctangent, MoveImage);
    }

    public override byte[] ReadFieldFile(int number) { base.ReadFieldFile(number); return FieldFile(number); }

    /// <summary>A Japanese executable: the party buffer alias layout is not established there.</summary>
    public bool Japanese { get; init; }
    private readonly Dictionary<int, byte[]> _partyBuffers = new();
    // Party buffer slot's drawing (8006fabc, else the member's own drawing), unpacked as 80077c98 holds it.
    private byte[]? PartyBuffer(int slot)
    {
        int drawing = Drawings[slot] != 0xff ? Drawings[slot] : Characters[slot];
        if (drawing == 0xff) return null;
        if (!_partyBuffers.TryGetValue(drawing, out var data)) _partyBuffers[drawing] = data = Xeno.Disc.XenoDisc.Unpack(FieldFile(drawing + 5));
        return data;
    }
    public override bool ReadOutsideVariables(int offset, bool unsigned, out int value)
    {
        value = 0;
        return !Japanese && FieldPartyBufferAlias.Read(offset, unsigned, FieldFile(FieldPartyBufferAlias.SoundBankFile).Length, PartyBuffer, out value);
    }
    public override bool WriteOutsideVariables(int offset, int value) =>
        !Japanese && FieldPartyBufferAlias.Write(offset, value, FieldFile(FieldPartyBufferAlias.SoundBankFile).Length, PartyBuffer);
    public override void ActorRig(int actor, int slot, int resource) { base.ActorRig(actor, slot, resource); Rigs.Bind(actor, slot, resource, ReadFieldFile); }
    public override int RigWord(int slot, int offset) => Rigs.Word(slot, offset);
    public override void RemoveRig(int slot) { base.RemoveRig(slot); Rigs.Remove(slot); }
    public override void PauseRig(int slot) { base.PauseRig(slot); Rigs.Pause(slot); }
    public override void StartRigAnimation(int slot, int animation) { base.StartRigAnimation(slot, animation); Rigs.Start(slot, animation); }
    public GteMatrix RigRecordFrame(int slot, int record) => Rigs.RecordFrame(slot, record);
    public GteMatrix? RigRecordFrameIfWritten(int slot, int record) => Rigs.RecordFrameIfWritten(slot, record);
}
