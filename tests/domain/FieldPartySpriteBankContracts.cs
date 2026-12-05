// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using Xeno.Field;
namespace Xeno.Tests.Domain;
internal static class FieldPartySpriteBankContracts
{
    public static void Run()
    {
        var buffers=new FieldPartySpriteBanks();int reads=0,replacements=0;
        byte[] Read(int drawing) {reads++;var b=new byte[0x900];BinaryPrimitives.WriteUInt32LittleEndian(b,3);BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4),16);BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8),20);BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(12),24);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0x85c),(ushort)(0xddf8+drawing));return b;}
        void Replaced(Xeno.Disc.SpriteBank bank,byte[] previous){if(ReferenceEquals(bank.Data,previous))throw new Exception("Reload did not replace decoded bytes");replacements++;}
        buffers.Prepare(1,new[]{0,2,255},Read,Replaced);
        Check(reads==2&&buffers.TryGet(0,out var loaded),"Initial nonempty party buffers were not loaded");
        buffers.TryGet(0,out loaded);var original=loaded.Bank;
        BinaryPrimitives.WriteUInt16LittleEndian(original.Data.AsSpan(0x85c),4);
        // Original1b044/1b3a8 contract: another human field neither reads nor erases the alias.
        buffers.Prepare(1,new[]{0,2,255},Read,Replaced);
        Check(reads==2&&original.U16(0x85c)==4,"Same-mode field handoff reloaded mutated bytes");
        buffers.Prepare(1,new[]{0,2,255},Read,Replaced,force:true);
        Check(reads==4&&replacements==2&&original.U16(0x85c)==0xddf8,"Menu-style reload did not restore the original bytes");
        buffers.Prepare(2,new[]{16,20,255},Read,Replaced);
        buffers.TryGet(0,out loaded);Check(ReferenceEquals(original,loaded.Bank)&&loaded.Drawing==16&&reads==6,"Graphics-mode change lost fixed buffer ownership or failed to read");
        // 80078b20 clears 8004f31c when the main loop leaves for a battle; 8001b158(0) then reads the retained drawings back
        // without restaging (a running program's cursor stays inside the same drawing) and leaves the mode cleared.
        buffers.InvalidateMode();Check(buffers.Restore(Read,Replaced)&&reads==8&&buffers.Mode==0&&buffers.Drawings[0]==16&&buffers.Drawings[1]==20,"Restarted field did not read back its retained drawings");
        buffers.Prepare(2,new[]{16,20,255},Read,Replaced);Check(reads==10&&buffers.Mode==2,"Fresh field init after the restart did not prepare its mode again");
        buffers.TryGet(1,out var next);BinaryPrimitives.WriteUInt16LittleEndian(next.Bank.Data.AsSpan(0x85c),0x1234);
        buffers.RemoveSlot(0,Replaced);buffers.TryGet(0,out loaded);
        Check(ReferenceEquals(original,loaded.Bank)&&loaded.Bank.U16(0x85c)==0x1234&&buffers.Drawings[0]==20&&buffers.Drawings[1]==255&&reads==10,"Party removal did not copy the next native buffer without a disc read");
        buffers.Retire();Check(buffers.Mode==0&&!buffers.TryGet(0,out _)&&buffers.Drawings[0]==255,"Module assets survived retirement");
        buffers.Prepare(1,new[]{0,255,255},Read,Replaced);buffers.TryGet(0,out loaded);Check(!ReferenceEquals(original,loaded.Bank)&&reads==11,"New module lifetime reused retired buffers");
        Console.WriteLine("FIELD_PARTY_SPRITE_BANKS_PASS same_mode_retained=1 menu_restored=1 changed_mode_reloaded=1 restart_restored=1 retained_restored=1 retired=1 shifted_bytes=1");
    }
    private static void Check(bool ok, string message) => ContractHelpers.Require(ok, message);
}
