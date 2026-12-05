// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Tests.Domain;

/// <summary>
/// A memory-card save made between two field record steps, against retail (cases from
/// tests/fieldvm/retail_record_save_cases.py: 800a31e8 and 800a3074 in the field sandbox, then the menu program's 801cbd90
/// save of the record they left). The campaign is the case's save record (<see cref="XenoSaveRecord.Read"/>); the field
/// runs on its own bank (<see cref="FieldVariableBank"/>) with the case's words, its record step
/// (<see cref="FieldInterpreter.RecordFrame"/>) and the scripts' writes; then <see cref="XenoMemoryCard.Save"/> must give
/// retail's card file byte for byte. Arguments: --record-save-cases=FILE --disc-image=disc1.bin.
/// </summary>
internal static class RecordSaveContracts
{
    private const int ActorCount = 4;
    private static int[] Ints(JsonElement array) => ContractHelpers.Ints(array);

    public static void Run(string file, string image)
    {
        using var disc = XenoDisc.OpenImage(image);
        var system = ResourceContainer.Split(XenoDisc.Unpack(disc.DirectoryFile(1, 5)));
        var codes = new XenoNameCodes(system[27], XenoFont.Load(disc).Lead);
        var installed = XenoNames.Load(disc);
        using var document = JsonDocument.Parse(File.ReadAllBytes(file));
        int cases = 0, lagging = 0, frozen = 0;
        foreach (var item in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            // The record as the running game holds it has its names in bytes; the campaign reads them in font codes.
            var record = Convert.FromHexString(item.GetProperty("record").GetString()!);
            for (int slot = 0; slot < XenoNames.Slots; slot++) { var span = record.AsSpan(slot * 20, 20); var code = new byte[20]; codes.ToCodes(span, code); code.CopyTo(span); }
            var world = XenoSaveRecord.Read(record, installed);
            world.PlayTime = item.GetProperty("play_time").GetUInt32();
            var enemy = Convert.FromHexString(item.GetProperty("enemy_words").GetString()!);
            for (int word = 0; word < XenoMemoryCard.EnemyWordCount; word++) world.EnemySharedWords[word] = BinaryPrimitives.ReadUInt16LittleEndian(enemy.AsSpan(word * 2));

            var script = new byte[FieldScript.EntryTable + ActorCount * 64 + 0x400];
            BinaryPrimitives.WriteUInt32LittleEndian(script.AsSpan(FieldScript.ActorCountOffset), ActorCount);
            var bank = new FieldVariableBank(new ScriptVariables(0, FieldVariableBank.Split), new ScriptVariables(FieldVariableBank.Split, FieldVariableBank.Split));
            var vars = Convert.FromHexString(item.GetProperty("vars").GetString()!);
            for (int offset = 0; offset < 0x400; offset += 2) bank.Write(offset, BinaryPrimitives.ReadUInt16LittleEndian(vars.AsSpan(offset)));
            var host = new UnboundFieldHost(Ints(item.GetProperty("party")))
            {
                Buttons = item.GetProperty("pad").GetInt32(), AccumulatedButtons = item.GetProperty("accumulated").GetInt32(),
                BattleCounter = item.GetProperty("counter").GetInt32(), ResultByte = item.GetProperty("result").GetInt32(),
                ControlledActor = item.GetProperty("controlled").GetInt32(),
                ClockTicks = item.GetProperty("clock_ticks").GetInt32(), ClockMode = item.GetProperty("clock_mode").GetInt32(),
                RecordVariables = world.Variables,
            };
            host.Menus.Resume = world.Resume;
            var vm = new FieldInterpreter(new FieldScript(script), bank, host);
            host.Control.RecordFrozen = item.GetProperty("frozen").GetInt32() == 1;
            var characters = Ints(item.GetProperty("characters")); var inGear = Ints(item.GetProperty("in_gear"));
            for (int slot = 0; slot < 3; slot++) { host.Characters[slot] = characters[slot]; host.InGear[slot] = inGear[slot] == 1; }
            host.Control.Field = unchecked((int)item.GetProperty("field").GetUInt32());
            host.RecordedSound.RequestedMusic = unchecked((int)item.GetProperty("music").GetUInt32());
            host.Camera.Pitch = item.GetProperty("pitch").GetInt32(); host.Camera.ViewHeading = item.GetProperty("heading").GetInt32();
            var actors = item.GetProperty("actors");
            for (int actor = 0; actor < ActorCount; actor++)
            {
                var words = actors[actor]; var at = Ints(words.GetProperty("position"));
                host.Actor(actor).Direction106 = (ushort)words.GetProperty("direction").GetInt32();
                host.Layers[actor] = words.GetProperty("layer").GetInt32();
                host.Positions[actor] = new Fixed3(at[0], at[1], at[2]);
            }
            var play = Ints(item.GetProperty("play")); host.PlayClock = (play[0], play[1], play[2]);

            vm.RecordFrame();
            foreach (var write in item.GetProperty("writes").EnumerateArray()) vm.Set(write[0].GetInt32(), write[1].GetInt32());

            var bankAfter = Convert.FromHexString(item.GetProperty("bank_after").GetString()!);
            for (int offset = 0; offset < 0x400; offset += 2)
                if ((bank.Read(offset, true) & 0xffff) != BinaryPrimitives.ReadUInt16LittleEndian(bankAfter.AsSpan(offset))) throw new Exception($"Record-save case {cases}: bank variable {offset:x} differs from retail.");
            var party = Ints(item.GetProperty("party_summary")); int slotNumber = item.GetProperty("slot").GetInt32();
            var card = XenoMemoryCard.Save(disc, world, party, slotNumber, item.GetProperty("disc").GetInt32(), out _);
            var retail = Convert.FromHexString(item.GetProperty("card").GetString()!);
            if (card.Length != retail.Length) throw new Exception($"Record-save case {cases}: the file is {card.Length} bytes, retail's {retail.Length}.");
            for (int at = 0; at < card.Length; at++) if (card[at] != retail[at]) throw new Exception($"Record-save case {cases}: file byte {at:x} is {card[at]:x2}, retail {retail[at]:x2}.");
            var recordAfter = Convert.FromHexString(item.GetProperty("record_after").GetString()!);
            if (!recordAfter.AsSpan(XenoSaveRecord.Variables, XenoSaveRecord.VariableBytes).SequenceEqual(bankAfter)) lagging++;
            if (host.Control.RecordFrozen) frozen++;
            cases++;
        }
        if (cases < 20 || lagging == 0) throw new Exception($"Too few record-save cases ({cases}, {lagging} with a lagging record).");
        Console.WriteLine($"XENO_RECORD_SAVE_PASS cases={cases} files_equal={cases} record_lags_bank={lagging} frozen={frozen} step=800a31e8 writes=800a3074 save=801cbd90");
    }
}
