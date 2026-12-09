// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Text.Json;
using System.Buffers.Binary;
using Xeno.Battle;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Tests.Domain;

/// <summary>Known caller-owned matrices remain untouched when original801e72cc has no rig to write.</summary>
internal static class FieldRigNoWriteContracts
{
    public static void Run(XenoDisc disc,string nativePath,string? stoppedPath=null)
    {
        int checks=0;
        void Check(bool value,string why){checks++;if(!value)throw new InvalidOperationException(why);}
        var rigs=new FieldGearRigs(null,static(_,_,_,_,_,_)=>{});
        GteMatrix[] sentinels=[
            new(11,-22,33,-44,55,-66,77,-88,99,1234567,-7654321,int.MinValue+17),
            new(short.MinValue,short.MaxValue,-1,0,1,4096,-4096,123,-456,int.MaxValue,0,-1)];
        foreach(var sentinel in sentinels)
        {
            var frame=sentinel;
            Check(!rigs.TryWriteRecordFrame(1,0,ref frame),"Missing slot reported a write");
            Check(frame==sentinel,"Missing slot changed caller rotation or translation");
            Check(!rigs.TryWriteRecordFrame(1,int.MaxValue,ref frame),"Empty-slot path checked nonexistent skeleton record");
            Check(frame==sentinel,"Empty-slot nonzero record changed caller matrix");
        }
        using var native=JsonDocument.Parse(File.ReadAllText(nativePath));
        foreach(var row in native.RootElement.GetProperty("rigCases").EnumerateArray())
        {
            if(!row.TryGetProperty("outputBefore",out var before))continue;
            byte[] bytes=Convert.FromHexString(before.GetString()!);
            var frame=Matrix(bytes);var nativePrevious=frame;
            Check(row.GetProperty("outputAfter").GetString()==before.GetString(),"Original oracle no-write case corrupted");
            Check(!rigs.TryWriteRecordFrame(row.GetProperty("slot").GetInt32(),row.GetProperty("record").GetInt32(),ref frame),"Original empty native slot reported typed write");
            Check(frame==nativePrevious,"Native sentinel matrix changed in typed projection");
        }
        var data=GearRigSource.Load(disc,1);
        var rig=rigs.Bind(14,1,1,data);
        var rootRow=native.RootElement.GetProperty("rigCases")[8];
        byte[] root=Convert.FromHexString(rootRow.GetProperty("rootMatrix").GetString()!);
        for(int i=0;i<root.Length;i+=2)rig.Skeleton.Set16(0,0x0c+i,BinaryPrimitives.ReadInt16LittleEndian(root.AsSpan(i)));
        var written=sentinels[0];
        Check(rigs.TryWriteRecordFrame(1,0,ref written),"Original positive root did not write");
        Check(written==Matrix(Convert.FromHexString(rootRow.GetProperty("output").GetString()!)),"Original positive root matrix mismatch");
        foreach(int record in new[]{0,1,rig.Skeleton.Count-1})
        {
            var expected=rigs.RecordFrame(1,record);
            var frame=sentinels[0];
            Check(rigs.TryWriteRecordFrame(1,record,ref frame),"Live valid rig did not write");
            Check(frame==expected,"Live write differs from canonical root/composed record frame");
        }
        bool refused=false;var invalid=sentinels[1];
        try{rigs.TryWriteRecordFrame(1,rig.Skeleton.Count,ref invalid);}catch(GearProgramException){refused=true;}
        Check(refused,"Live invalid skeleton record was silently admitted");
        Check(invalid==sentinels[1],"Invalid record partially overwrote caller matrix");
        var previous=rigs.RecordFrame(1,1);var retained=previous;
        rigs.Remove(1);
        Check(!rigs.TryWriteRecordFrame(1,1,ref retained),"Freed rig reported write");
        Check(retained==previous,"Freed rig overwrote caller's previous valid matrix");
        retained=sentinels[1];
        Check(!rigs.TryWriteRecordFrame(1,1,ref retained),"Second missing read reported write");
        Check(retained==sentinels[1],"Missing read used cached prior matrix instead of leaving current caller value");
        if(stoppedPath!=null)checks+=StoppedBirth(disc,stoppedPath);
        checks+=FreedSlotBirth(disc);
        Console.WriteLine($"FIELD_RIG_NO_WRITE checks={checks} original_asset=rig1 PASS");
    }
    private sealed class MissingSource: IFieldParticleSource
    {
        public uint Seed=0x12345678;public int MissingCalls;
        public int Random(){Seed=unchecked(Seed*0x41c64e6d+0x3039);return(int)(Seed>>16&0x7fff);}
        public Fixed3 EntityPosition(int actor)=>default;
        public int EntityFacing(int actor)=>0;
        public int EntityScale(int actor)=>0x1000;
        public GteMatrix WholeMatrix(int actor)=>new(4096,0,0,0,4096,0,0,0,4096,0,0,0);
        public GteMatrix RigRecordFrame(int slot,int record){MissingCalls++;throw new GearProgramException("Explicit unit empty rig has no known matrix");}
        public GteMatrix? RigRecordFrameIfWritten(int slot,int record){MissingCalls++;return null;}
    }
    private readonly record struct ParticleRecord(int X,int Y,int Z,int Vx,int Vy,int Vz,int Life);
    private sealed class RigSource: IFieldParticleSource
    {
        public GteMatrix? Frame;public uint Seed=0x12345678;
        public int Random(){Seed=unchecked(Seed*0x41c64e6d+0x3039);return(int)(Seed>>16&0x7fff);}
        public Fixed3 EntityPosition(int actor)=>default;
        public int EntityFacing(int actor)=>0;
        public int EntityScale(int actor)=>0x1000;
        public GteMatrix WholeMatrix(int actor)=>new(4096,0,0,0,4096,0,0,0,4096,0,0,0);
        public GteMatrix RigRecordFrame(int slot,int record)=>Frame??throw new GearProgramException("Explicit unit empty rig has no known matrix");
        public GteMatrix? RigRecordFrameIfWritten(int slot,int record)=>Frame;
    }
    internal static int FreedSlotBirth(XenoDisc disc)
    {
        int checks=0;void Check(bool v,string why){checks++;if(!v)throw new InvalidOperationException(why);}
        byte[] overlay=XenoDisc.Unpack(disc.DirectoryFile(FieldVram.OverlayDirectory,FieldVram.OverlayFile));
        // Once a birth has written sp+0x30, a birth on a freed rig slot turns by that rotation about the origin: the same
        // particle as a birth whose rig wrote that rotation with no translation.
        var rotation=new GteMatrix(0,-4096,0,4096,0,0,0,0,4096,300,-200,100);
        ParticleRecord Born(GteMatrix? second)
        {
            var source=new RigSource{Frame=rotation};var groups=new FieldParticleGroups(overlay);var templates=new FieldParticles();
            var b=templates.Bank[0];b.Count=2;b.Flags=0x10;b.Rig=1;b.Bone=0;b.EmissionTicks=5;b.StartX=40;b.StartY=-8;b.StartZ=16;
            int group=groups.Start(14,templates);var running=groups.Group[group]!;
            var first=running.Particles[0][0];first.Live=1;first.Birth=1;first.Life=20;first.Vx=7;first.Vy=0;first.Vz=0;
            var view=new FieldParticleView(new(4096,0,0,0,4096,0,0,0,4096,0,0,0),0,0,0x100,0,0,0);
            groups.Frame(source,view);
            source.Frame=second;
            var p=running.Particles[0][1];p.Live=1;p.Birth=1;p.Life=20;p.X=12;p.Y=23;p.Z=34;p.Vx=1;p.Vy=2;p.Vz=3;
            groups.Frame(source,view);
            return new(p.X,p.Y,p.Z,p.Vx,p.Vy,p.Vz,p.Life);
        }
        Check(Born(null)==Born(rotation with{TX=0,TY=0,TZ=0}),"Freed-slot birth did not turn by the last birth's rotation about the origin");
        Check(Born(null)!=Born(rotation),"Freed-slot check cannot tell the origin from the rig's translation");
        return checks;
    }
    private static int StoppedBirth(XenoDisc disc,string path)
    {
        int checks=0;void Check(bool v,string why){checks++;if(!v)throw new InvalidOperationException(why);}
        byte[] overlay=XenoDisc.Unpack(disc.DirectoryFile(FieldVram.OverlayDirectory,FieldVram.OverlayFile));
        using var native=JsonDocument.Parse(File.ReadAllText(path));
        foreach(var row in native.RootElement.GetProperty("cases").EnumerateArray())
        {
            var source=new MissingSource();var groups=new FieldParticleGroups(overlay);var templates=new FieldParticles();
            var bank=templates.Bank[0];bank.Count=1;bank.EmissionTicks=5;bank.Flags=0x10;bank.Rig=1;bank.Bone=0;
            int group=groups.Start(14,templates);var running=groups.Group[group]!;var p=running.Particles[0][0];
            // Explicit native-oracle UNIT initial record; all later changes are public Stop/Frame only.
            p.Live=1;p.Birth=(ushort)row.GetProperty("initialBirth").GetInt32();p.Life=20;p.X=12;p.Y=23;p.Z=34;p.Vx=1;p.Vy=2;p.Vz=3;
            groups.Stop(14,1);
            Check(p.Life==1&&running.Banks[0].EmissionTicks==0,"Actual Stop1 did not retire emission/lifetime");
            var view=new FieldParticleView(new(4096,0,0,0,4096,0,0,0,4096,0,0,0),0,0,0x100,0,0,0);
            foreach(var frame in row.GetProperty("frames").EnumerateArray())
            {
                groups.Frame(source,view);
                Check(p.Birth==frame.GetProperty("birth").GetInt32(),"Native stopped Birth mismatch");
                Check(p.Life==frame.GetProperty("life").GetInt32(),"Native stopped Life mismatch");
                Check(p.Live==frame.GetProperty("live").GetInt32(),"Native stopped Live mismatch");
                Check((groups.Group[group]!=null?1:0)==frame.GetProperty("inUse").GetInt32(),"Native stopped group retirement mismatch");
                Check(running.Banks[0].EmissionTicks==frame.GetProperty("emission").GetInt32(),"Native stopped emission mismatch");
                Check(source.Seed==frame.GetProperty("seed").GetUInt32(),"Stopped path changed native RNG");
                Check(groups.Drawn.Count==0,"Unwritten stopped transform became observable Draw");
            }
            Check(source.MissingCalls==row.GetProperty("nativeEmptyRigCalls").GetInt32(),"Native empty lookup count mismatch");
            Check(row.GetProperty("nativeDrawCalls").GetInt32()==0,"Oracle unexpectedly includes observable Draw");
        }
        // This exception family remains strict: an active visible particle cannot acquire an invented transform.
        foreach(bool emitting in new[]{false,true})
        {
            var groups=new FieldParticleGroups(overlay);var templates=new FieldParticles();var b=templates.Bank[0];b.Count=1;b.Flags=0x10;b.Rig=1;b.Bone=0;b.EmissionTicks=(short)(emitting?5:0);
            int group=groups.Start(14,templates);var p=groups.Group[group]!.Particles[0][0];p.Live=1;p.Birth=1;p.Life=(ushort)(emitting?1:20);
            bool refused=false;try{groups.Frame(new MissingSource(),new(new(4096,0,0,0,4096,0,0,0,4096,0,0,0),0,0,0x100,0,0,0));}catch(InvalidOperationException error) when(error.Message.Contains("observable stack rotation unwritten")){refused=true;}
            Check(refused,"Observable or still-emitting missing transform was silently admitted");
        }
        return checks;
    }
    private static GteMatrix Matrix(byte[] b)
    {
        short H(int o)=>BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(o));
        int W(int o)=>BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(o));
        return new(H(0),H(2),H(4),H(6),H(8),H(10),H(12),H(14),H(16),W(20),W(24),W(28));
    }
}
