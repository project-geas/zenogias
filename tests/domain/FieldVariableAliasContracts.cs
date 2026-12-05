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
        Console.WriteLine("FIELD_VARIABLE_ALIAS_PASS raw8004=4 pc=6 low4_preserved ordinary_odd=1 unknown_rejected=1");
    }
    private static void Check(bool ok, string message) => ContractHelpers.Require(ok, message);
}
