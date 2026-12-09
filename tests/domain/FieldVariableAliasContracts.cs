// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using Xeno.Field;
namespace Xeno.Tests.Domain;
internal static class FieldVariableAliasContracts
{
    private sealed class Host : UnboundFieldHost
    {
        public readonly byte[] Sprite = new byte[0x14000];
        public override int CharacterGear(int character) => character == 3 ? 4 : 0;
        public override bool WriteOutsideVariables(int offset, int value)
        {
            if (offset != 0x8004) return false;
            BinaryPrimitives.WriteUInt16LittleEndian(Sprite.AsSpan(0x85c), (ushort)value);
            return true;
        }
    }
    private sealed class ReadHost(byte[] buffer) : UnboundFieldHost
    {
        public int Expected => BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(0x8626));
        public override bool ReadOutsideVariables(int offset, bool unsigned, out int value) =>
            FieldPartyBufferAlias.Read(offset, unsigned, 0x6f8c, s => s == 0 ? buffer : null, out value);
    }
    public static void Run()
    {
        var file = new byte[0x84 + 64 + 7]; BitConverter.GetBytes(1).CopyTo(file, 0x80);
        new byte[] {0xfe,0xc7,3,0x80,4,0x80,0}.CopyTo(file,0x84+64);
        var host = new Host(); var bank = new FieldVariableBank(new ScriptVariables(),new ScriptVariables());
        bank.Write(4,0x2222); var vm = new FieldInterpreter(new FieldScript(file),bank,host);
        vm.Select(0); vm.JumpTo(0); vm.Run(1);
        Check(vm.Entity.Pc==6 && bank.Read(4,true)==0x2222 && BinaryPrimitives.ReadUInt16LittleEndian(host.Sprite.AsSpan(0x85c))==4,"original FEC7 raw destination/PC was changed");
        vm.Set(5,0x12345); Check(bank.Read(4,true)==0x2345,"ordinary odd variable offset changed");
        bool rejected=false; try { vm.Set(0x8006,1); } catch(ArgumentOutOfRangeException) {rejected=true;} Check(rejected,"unowned native memory accepted");
        // The layout tests/test_field_variable_alias.py checks against the original allocator: with the retail sound bank
        // (6f90h bytes) offset 8004h is party buffer 0's byte 85ch; Perfect Works field 84's stray e0 (6f8ch) reads fdcah,
        // buffer 0's byte 8626h. Offsets before the first buffer or past the third are not modelled.
        Check(FieldPartyBufferAlias.Locate(0x8004, 0x6f90, out int slot, out int index) && slot == 0 && index == 0x85c, "8004h is not party buffer 0's byte 85ch");
        Check(FieldPartyBufferAlias.Locate(0xfdca, 0x6f8c, out slot, out index) && slot == 0 && index == 0x8626, "fdcah is not party buffer 0's byte 8626h");
        Check(FieldPartyBufferAlias.Locate(0x8000 + 0x14008 * 0, 0x6f90, out slot, out _) && slot == 0, "8000h is not in buffer 0");
        Check(!FieldPartyBufferAlias.Locate(0x900, 0x6f90, out _, out _), "an offset in the sound bank was placed in a party buffer");
        // An out-of-bank read takes the buffer's halfword, signed by the script bitmap's bit; an empty slot is refused.
        var buffer = new byte[0x14000]; buffer[0x8626] = 0x34; buffer[0x8627] = 0x92;
        Check(FieldPartyBufferAlias.Read(0xfdca, true, 0x6f8c, s => s == 0 ? buffer : null, out int read) && read == 0x9234, "unsigned buffer read");
        Check(FieldPartyBufferAlias.Read(0xfdca, false, 0x6f8c, s => s == 0 ? buffer : null, out read) && read == unchecked((short)0x9234), "signed buffer read");
        Check(!FieldPartyBufferAlias.Read(0xfdca, false, 0x6f8c, _ => null, out _), "an empty party slot was read");
        // The signedness bit of fdcah lies at script byte fdch (the bitmap indexed past its 80h bytes): clear, so signed.
        var large = new byte[0x1000]; BitConverter.GetBytes(1).CopyTo(large, 0x80);
        var readHost = new ReadHost(buffer); var readVm = new FieldInterpreter(new FieldScript(large), new FieldVariableBank(new ScriptVariables(), new ScriptVariables()), readHost);
        readVm.Select(0); Check(readVm.Get(0xfdca) == readHost.Expected, "the interpreter did not route an out-of-bank read to its host");
        Console.WriteLine("FIELD_VARIABLE_ALIAS_PASS raw8004=4 pc=6 low4_preserved ordinary_odd=1 unknown_rejected=1 party_buffer_reads=1");
    }
    private static void Check(bool ok, string message) => ContractHelpers.Require(ok, message);
}
