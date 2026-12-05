// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xeno.Battling;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Tests.Domain;

/// <summary>
/// The Battling program's 2-D layer against retail (tests/validate_battling_draw.py: the whole program under unicorn from its
/// entry, one scripted pad word a frame). The program's own menu (launch 1) is replayed as BattlingMode runs it: the program
/// start (the menu tables, Gear list, options, the round set-up, the fire), then per frame the menu's state handler on the
/// pad, its help lines, the fire's step on odd frames and the loop's draw 80084a64. Each frame's packets after the frame
/// block's clear and draw environment are compared word for word in the GPU's order, and every VRAM load of the frame.
/// </summary>
public static class BattlingDrawContracts
{
    private static (BattlingProgram Program, BattlingContent Content, FieldTextSource Text) LoadBattling(XenoDiscSet discs)
    {
        var disc = discs.Disc(1);
        var program = new BattlingProgram(disc);
        var text = new FieldTextSource(XenoFont.Load(disc), XenoDisc.Unpack(disc.DirectoryFile(1, 5)), static slot => [], static code => 0, FieldTextSource.ButtonMap(disc.Executable()));
        return (program, new BattlingContent(program), text);
    }

    public static void Run(string file, string discRoot)
    {
        using var document=JsonDocument.Parse(System.IO.File.ReadAllText(file));
        using var discs=XenoDiscSet.Open(discRoot);
        var (program, content, text) = LoadBattling(discs);
        int frames=0, packets=0, words=0, uploads=0, soundCalls=0;
        foreach (var scenario in document.RootElement.GetProperty("scenarios").EnumerateArray())
        {
            string name=scenario.GetProperty("name").GetString()!;
            var launch=scenario.GetProperty("launch").EnumerateArray().Select(static x => (byte)x.GetInt32()).ToArray();
            var request=new BattlingRequest((BattlingLaunch)launch[0],(BattlingRule)launch[1],launch[2],launch[3],launch[4],launch[5]);
            var pictures=new BattlingPictures(program);
            // The sound manager over a recording driver: 8008e620 at the program start, each frame's requests, 8008eadc.
            var output=new RecordingSound();
            BattlingSession.OptionWord=0;
            // 80085708..80085770: the STIER bout's arena colours (BattlingInstallation.ArenaPalette).
            var arena=program.ArenaColourByOpponent();
            var session=new BattlingSession(program,content,program.Terrain(),pictures.Vram,(rule,gear) => rule==arena.Rule && gear==arena.Gear?arena.Index:0,text,output) { Progress=0 };
            var script=scenario.GetProperty("script").EnumerateArray().Select(static x => (ushort)x.GetInt32()).ToArray();
            // The oracle's machine replaces the kernel pad read 80036420: held, pressed and repeat are the frame's word and its
            // new bits; no pad types are written.
            ushort previous=0;
            session.VerticalBlanks=static _ => 0;
            // Exports before the oracle fed the pad-sample queue (80035cdc) ran the fight with an empty queue.
            session.PadSamples=scenario.TryGetProperty("queue",out var queue) && queue.GetBoolean();
            // The oracle reads files at once: the load wait is the loop's one frame.
            session.LoadFrames=static _ => 1;
            // Exports that name the pad types (80035734: a digital pad in port 1) carry "pads"; older ones had none in either port.
            byte type0=(byte)(scenario.TryGetProperty("pads",out var pads)?pads[0].GetInt32():0);
            session.PadDriver=held => { ushort pressed=(ushort)(held&~previous); previous=held; return new BattlingKernelPad(pressed,pressed,type0,0); };
            session.Start(request,scenario.GetProperty("seed").GetUInt32());
            // The program start's loads (text colours, the fire's colours) belong to the first frame.
            var startLoads=session.Overlay.Uploads.ToList();
            output.Calls.Clear();
            int frame=0;
            foreach (var retail in scenario.GetProperty("frames").EnumerateArray())
            {
                ushort held=frame<script.Length?script[frame]:(ushort)0;
                session.Step(held,0);
                if (frame==0) session.Overlay.Uploads.InsertRange(0,startLoads);
                var retailSounds=scenario.GetProperty("sounds").EnumerateArray().Where(c => c[0].GetInt32()==frame && c[1].GetString() is "play" or "pan" or "volume" or "stop_channel" or "playing")
                    .Select(static c => c[1].GetString()+" "+string.Join(' ',Enumerable.Range(2,c[1].GetString()=="playing"?1:4).Select(i => (int)c[i].GetInt64()))).ToList();
                if (!retailSounds.SequenceEqual(output.Calls)) throw new Exception($"Battling draw {name} frame {frame} sounds: port [{string.Join(", ",output.Calls)}], retail [{string.Join(", ",retailSounds)}].{Probe(retail,session.Match)}");
                soundCalls+=output.Calls.Count; output.Calls.Clear();
                try { Compare(name,frame,retail,session.Overlay,session.ArenaDrawn,ref packets,ref words,ref uploads); }
                catch (Exception error) { throw new Exception(error.Message+" Port's printed text: "+string.Concat(session.Menu.Glyphs.Select(static g => g.Code)),error); }
                frame++; frames++;
            }
        }
        Console.WriteLine($"XENO_BATTLING_DRAW_PASS frames={frames} packets={packets} words={words} uploads={uploads} sound_calls={soundCalls}");
    }

    /// <summary>
    /// --battling-flow=FIRST:SECOND: a one-round field bout between two computer-driven Gears (the menu's COM VS COM) run
    /// through the session until it leaves: the knock-out must go through the replay (state 4) and the victory text (state 8)
    /// to the between-rounds decision (2) and out (3), and every frame must draw.
    /// </summary>
    public static void Flow(string gears, string discRoot)
    {
        var parts=gears.Split(':').Select(byte.Parse).ToArray();
        using var discs=XenoDiscSet.Open(discRoot);
        var (program, content, text) = LoadBattling(discs);
        var session=new BattlingSession(program,content,program.Terrain(),new BattlingPictures(program).Vram,static (rule,gear) => 0,text,new RecordingSound());
        session.Start(new BattlingRequest(BattlingLaunch.Bout,BattlingRule.Bout,parts[0],parts[1],1,2),0x1234);
        session.Match.FirstComputer=1;
        var states=new List<int>(); var counts=new Dictionary<int,int>(); int frames=0, drawn=0;
        while (!session.Finished && frames<40000)
        {
            session.Step(0,0); frames++;
            int state=session.Match.State.ProgramState;
            if (states.Count==0 || states[^1]!=state) states.Add(state);
            counts[state]=counts.GetValueOrDefault(state)+1;
            if (session.Overlay.Links.Count>0) drawn++;
        }
        string sequence=string.Join(",",states);
        if (!session.Finished || !sequence.Contains("1,4,8,2")) throw new Exception($"Battling flow {gears}: states {sequence} after {frames} frames.");
        Console.WriteLine($"XENO_BATTLING_FLOW_PASS gears={gears} frames={frames} states={sequence} replay_frames={counts.GetValueOrDefault(4)} victory_frames={counts.GetValueOrDefault(8)} drawn={drawn} result=0x{session.Match.Result:x2}");
    }

    static void Compare(string scenario, int frame, JsonElement retail, BattlingOverlay overlay, bool arena, ref int packets, ref int words, ref int uploads)
    {
        var all=retail.GetProperty("packets").EnumerateArray().Select(static p => p.EnumerateArray().Skip(1).Select(static w => (uint)w.GetInt64()).ToArray()).ToList();
        if (retail.TryGetProperty("entries",out var entryList))
        {
            // The oracle names the order-table entry each packet hangs from: -1 the frame's own entry before the scene's table
            // (80092938's links made after the splice 8008ae1c; the draw environment's E3h..E5h belong to the presentation),
            // 1.. the scene's table (the 3-D, or the menu loop's fire and menu), 0 the links made before the splice.
            var entries=entryList.EnumerateArray().Select(static e => e.GetInt32()).ToArray();
            var before=all.Where((p,i) => entries[i]<0 && p[0]>>24 is not (0xe3 or 0xe4 or 0xe5)).ToList();
            var table=all.Where((p,i) => entries[i]>=1).ToList();
            var after=all.Where((p,i) => entries[i]==0).ToList();
            if (!overlay.Spliced && entries.All(static e => e<0))
            {
                // A frame without the scene's table (80084ae0): every link of 80092938 in one list.
                Same(scenario,frame,"frame",overlay.Drawn().Select(static p => p.Words).ToList(),before);
                packets+=before.Count; words+=before.Sum(static p => p.Length);
                CompareLoads(scenario,frame,retail,overlay,ref uploads);
                return;
            }
            Same(scenario,frame,"before the scene",overlay.BeforeScene().Select(static p => p.Words).ToList(),before);
            if (!arena) Same(scenario,frame,"scene table",overlay.Scene().Select(static p => p.Words).ToList(),table);
            // In an arena frame the scene's table is the 3-D (and the effects' lines, which the port also links there): not compared.
            Same(scenario,frame,"after the scene",overlay.AfterScene().Select(static p => p.Words).ToList(),after);
            packets+=before.Count+after.Count+(arena?0:table.Count); words+=before.Sum(static p => p.Length)+after.Sum(static p => p.Length)+(arena?0:table.Sum(static p => p.Length));
        }
        else
        {
            // An export without entries: the frame block's clear TILE and E1h, the draw environment's E3h..E5h, then the layer.
            int start=all.FindLastIndex(static p => p[0]>>24 is 0xe3 or 0xe4 or 0xe5)+1;
            var expected=all.Skip(start).ToList();
            var port=overlay.Scene().Concat(overlay.AfterScene()).Select(static p => p.Words).ToList();
            Same(scenario,frame,"layer",port,expected);
            packets+=port.Count; words+=port.Sum(static p => p.Length);
        }
        CompareLoads(scenario,frame,retail,overlay,ref uploads);
    }

    static void CompareLoads(string scenario, int frame, JsonElement retail, BattlingOverlay overlay, ref int uploads)
    {
        // The layer's loads: everything at x 0x140 (the text colours, the help and text windows' strips, the fire's picture)
        // and the fire's colours (0, 0x1fd); the textures' loads at the program start are the pictures' (BattlingTableContracts).
        var loads=retail.GetProperty("uploads").EnumerateArray().Select(static u => u.EnumerateArray().Select(static w => w.GetInt32()).ToArray())
            .Where(static l => l[0]==0x140 || (l[0],l[1]) is (0,0x1fd)).ToList();
        if (loads.Count!=overlay.Uploads.Count) throw new Exception($"Battling draw {scenario} frame {frame}: port {overlay.Uploads.Count} VRAM loads, retail {loads.Count} ({string.Join(", ",loads.Select(static l => $"{l[0]:x},{l[1]:x} {l[2]:x}x{l[3]:x}"))}; port {string.Join(", ",overlay.Uploads.Select(static l => $"{l.X:x},{l.Y:x} {l.Width:x}x{l.Height:x}"))}).");
        for (int index=0;index<loads.Count;index++)
        {
            var (x,y,width,height,data)=overlay.Uploads[index]; var l=loads[index];
            if (l[0]!=x || l[1]!=y || l[2]!=width || l[3]!=height) throw new Exception($"Battling draw {scenario} frame {frame} load {index}: port {x:x},{y:x} {width:x}x{height:x}, retail {l[0]:x},{l[1]:x} {l[2]:x}x{l[3]:x}.");
            for (int k=0;k<width*height;k++) if (data[k]!=l[4+k]) throw new Exception($"Battling draw {scenario} frame {frame} load {index} ({x:x},{y:x}) word {k}: port {data[k]:x4}, retail {l[4+k]:x4}.");
            uploads++;
        }
    }

    /// <summary>The fight's points of the frame, the port's against the oracle's (when it exported them).</summary>
    static string Probe(JsonElement retail, BattlingMatch match)
    {
        if (!retail.TryGetProperty("probe",out var probe)) return "";
        string V(in BattlingVector v)=>$"{v.X},{v.Y},{v.Z}";
        string R(string key)=>string.Join(",",probe.GetProperty(key).EnumerateArray().Select(static x => x.GetInt32()));
        return $" Eye port {V(match.Camera.Eye)} retail {R("eye")}; reference port {V(match.Camera.Reference)} retail {R("reference")}; first port {V(match.First.Position)} retail {R("first")}; second port {V(match.Second.Position)} retail {R("second")}; first top port {V(match.First.BodyTop)} retail {R("first_top")}; second top port {V(match.Second.BodyTop)} retail {R("second_top")}.";
    }

    static void Same(string scenario, int frame, string part, List<uint[]> port, List<uint[]> expected)
    {
        if (port.Count!=expected.Count) throw new Exception($"Battling draw {scenario} frame {frame} {part}: port {port.Count} packets, retail {expected.Count}: {Describe(port)} / {Describe(expected)}");
        for (int index=0;index<port.Count;index++)
            if (!port[index].SequenceEqual(expected[index])) throw new Exception($"Battling draw {scenario} frame {frame} {part} packet {index}: port {string.Join(' ',port[index].Select(static w => w.ToString("x8")))}, retail {string.Join(' ',expected[index].Select(static w => w.ToString("x8")))}");
    }

    sealed class RecordingSound : IBattlingSoundOutput
    {
        public readonly List<string> Calls=new();
        public void PlayOnChannel(int sound, int driverChannel, int volume, int pan)=>Calls.Add($"play {sound} {driverChannel} {volume} {pan}");
        public void PanChannel(int driverChannel, int pan)=>Calls.Add($"pan {driverChannel} {pan}");
        public void SetChannelVolume(int driverChannel, int volume)=>Calls.Add($"volume {driverChannel} {volume}");
        public void StopChannel(int driverChannel)=>Calls.Add($"stop_channel {driverChannel}");
        public void StopAllSounds() { }
        public int SoundChannels(int sound) { Calls.Add($"playing {sound}"); return 0; }
    }

    static string Describe(List<uint[]> packets)=>(packets.Count>48?"("+(packets.Count-48)+" more) ":"")+string.Join(" ",packets.TakeLast(48).Select(static p => (p[0]>>24).ToString("x2")+(p.Length>1?"@"+(p[1]&0xffff).ToString("x")+","+(p[1]>>16).ToString("x"):"")));
}
