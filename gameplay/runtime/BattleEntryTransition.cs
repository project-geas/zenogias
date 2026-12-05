// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno;

/// <summary>How the entry routine's primitives meet the frame buffer: the standard pieces replace it, the tile routine
/// adds to it (semi-transparency mode 1) and the wave routine averages with it (mode 0).</summary>
public enum BattleEntryBlend : byte { Opaque, Add, Average }

/// <summary>The battle program's entry routines (800b8098), stepped one retail frame at a time. Every routine draws the
/// captured 320 by 224 field screen (stored at 2c0,100 with every pixel's mask bit set) as textured triangles through
/// a 512 projection centred on 160,112, once per VSync(2) frame, so one step is 1/30 s.
/// <list type="bullet">
/// <item>Encounter, Scripted and any mode above 5 (800b7870, 86 frames): 20 by 14 cells of 16 pixels, each cut into two
/// triangles (800b7424). A piece waits distance / 1024 frames, then flies at the viewer from depth 4000 with its
/// own spin, drag of 1/16 per frame and gravity (800b6f0c). Pieces start at shade ff (twice the texture) and lose
/// 6 each time their buffer's primitive is updated; the clear colour starts white and loses 12 per buffer use.</item>
/// <item>Zoom and Fade (801e8588, 801e893c, 82 frames, black clear): 10 by 7 cells of 32 pixels at depth 2000,
/// additive, shade 80 losing 3 per buffer use (801e7f4c). Zoom approaches by 40 per frame; Fade sets
/// 801e963c, which holds the depth.</item>
/// <item>Bulge and Ripple (801e91e8, 801e9594, 82 frames, black clear): the 20 by 14 mesh at depth 2000, averaged with
/// the cleared buffer, every vertex displaced in depth by a wave of its distance from the centre (801e8a64) and
/// shaded 80 plus that displacement / 32. Bulge (801e8964, flag 801e9680 clear) uses cos(3 d / 5) with an amplitude
/// growing 600 per frame, approaches by 40 + 10 n and darkens by 14 per frame from frame 25. Ripple uses
/// sin(phase + 2 d), phase 700 + a0 n, amplitude 400 + 80 n until frame 67 and then darkens by 18 per frame, and
/// approaches by 3c per frame.</item>
/// </list>
/// The standard pieces start as 800b7424 lays them out at the battle's start (<see cref="Xeno.Combat.BattleEntryCapture"/>,
/// which draws their rand() and which the battle loader reads); this steps them from there.</summary>
public sealed class BattleEntryTransition
{
    public const int SourceHz=30, Width=320, Height=224;
    private const int CentreX=160, CentreY=112, Projection=512;
    private static int Sin(int angle)=>Xeno.Battling.BattlingMath.Sin(angle);
    private static int Cos(int angle)=>Xeno.Battling.BattlingMath.Cos(angle);

    public readonly BattleEntryMode Mode;
    public readonly BattleEntryBlend Blend;
    /// <summary>The routine's own frame count (retail also waits for the battle to load before leaving it).</summary>
    public readonly int Frames;
    public readonly int TriangleCount;
    public int Frame { get; private set; }
    public bool Finished=>Frame>=Frames;
    /// <summary>The draw environment's clear level for the frame just stepped (all three channels are equal).</summary>
    public byte Clear { get; private set; }
    /// <summary>Captured-screen texel of each triangle corner, in source pixels.</summary>
    public readonly float[] U, V;
    /// <summary>Projected corners of the frame just stepped, in source pixels.</summary>
    public readonly float[] X, Y;
    /// <summary>Corner shades of the frame just stepped; 80 leaves the texel unchanged and ff doubles it.</summary>
    public readonly byte[] Shade;
    /// <summary>Summed view depth per triangle, the ordering key (far first), and whether the frame draws it.</summary>
    public readonly int[] Depth; public readonly bool[] Drawn;

    // Standard pieces and tiles: one record per triangle.
    private readonly int[] _px, _py, _pz, _vx, _vy, _vz, _gravity, _delay;
    private readonly short[] _rx, _ry, _rz, _sx, _sy, _sz;
    private readonly byte[] _shade0, _shade1;
    private readonly short[] _localX, _localY;
    // Wave mesh: one record per corner.
    private readonly int[] _distance;
    private int _brightness, _phase, _amplitude, _step, _depth, _buffer;
    private readonly byte[] _clear=new byte[2];
    public BattleEntryTransition(BattleEntryMode mode, Xeno.Combat.BattleEntryCapture? pieces)
    {
        Mode=mode;
        bool standard=mode is BattleEntryMode.Encounter or BattleEntryMode.Scripted, tiles=mode is BattleEntryMode.Zoom or BattleEntryMode.Fade;
        if (!standard && !tiles && mode is not (BattleEntryMode.Bulge or BattleEntryMode.Ripple)) throw new ArgumentOutOfRangeException(nameof(mode));
        int columns=tiles?10:20, rows=tiles?7:14, cell=tiles?32:16;
        Frames=standard?0x56:0x52; Blend=standard?BattleEntryBlend.Opaque:tiles?BattleEntryBlend.Add:BattleEntryBlend.Average;
        TriangleCount=columns*rows*2; int corners=TriangleCount*3;
        U=new float[corners]; V=new float[corners]; X=new float[corners]; Y=new float[corners]; Shade=new byte[corners]; Depth=new int[TriangleCount]; Drawn=new bool[TriangleCount];
        _localX=new short[corners]; _localY=new short[corners];
        _px=new int[TriangleCount]; _py=new int[TriangleCount]; _pz=new int[TriangleCount];
        _vx=_vy=_vz=_gravity=_delay=Array.Empty<int>(); _rx=_ry=_rz=_sx=_sy=_sz=Array.Empty<short>(); _shade0=_shade1=Array.Empty<byte>(); _distance=Array.Empty<int>();
        // Corner tables 800c3594/800c35ac (and their copies at 801e9640, 801e9684): the first triangle of a cell hangs
        // from a point 5/16 into the cell, the second from 11/16, in units of 1/32 (standard) or 1/16 pixel.
        int unit=standard?32:16, near=cell*5/16*unit, far=cell*11/16*unit;
        int index=0;
        for (int set=0;set<2;set++)
            for (int row=0;row<rows;row++)
                for (int column=0;column<columns;column++,index++)
                {
                    int corner=index*3, left=column*cell, top=row*cell;
                    if (set==0)
                    {
                        _px[index]=(left-CentreX)*unit+near; _py[index]=(top-CentreY)*unit+near;
                        Local(corner,-near,-near,left,top); Local(corner+1,far,-near,left+cell,top); Local(corner+2,-near,far,left,top+cell);
                    }
                    else
                    {
                        _px[index]=(left-CentreX)*unit+far; _py[index]=(top-CentreY)*unit+far;
                        Local(corner,near,-far,left+cell,top); Local(corner+1,near,near,left+cell,top+cell); Local(corner+2,-far,near,left,top+cell);
                    }
                    _pz[index]=standard?0x4000:0x2000;
                }
        if (standard)
        {
            _vx=new int[TriangleCount]; _vy=new int[TriangleCount]; _vz=new int[TriangleCount]; _gravity=new int[TriangleCount]; _delay=new int[TriangleCount];
            _rx=new short[TriangleCount]; _ry=new short[TriangleCount]; _rz=new short[TriangleCount]; _sx=new short[TriangleCount]; _sy=new short[TriangleCount]; _sz=new short[TriangleCount];
            _shade0=new byte[TriangleCount]; _shade1=new byte[TriangleCount];
            if (pieces==null) throw new ArgumentNullException(nameof(pieces),"The standard entry steps the pieces 800b7424 laid out.");
            for (index=0;index<TriangleCount;index++)
            {
                // 800b7424's piece: start, launch velocity, delay, gravity and spin (the angles start 0).
                var piece=pieces[index];
                if (piece.X!=_px[index] || piece.Y!=_py[index] || piece.Z!=_pz[index]) throw new InvalidOperationException($"Entry piece {index} starts elsewhere than its corner table.");
                _vx[index]=piece.VelocityX; _vy[index]=piece.VelocityY; _vz[index]=piece.VelocityZ;
                _delay[index]=piece.Delay; _gravity[index]=piece.Gravity;
                _sx[index]=piece.SpinX; _sy[index]=piece.SpinY; _sz[index]=piece.SpinZ;
                _shade0[index]=_shade1[index]=0xff;
            }
            _clear[0]=_clear[1]=0xff;
        }
        else if (tiles) { _shade0=new byte[TriangleCount]; _shade1=new byte[TriangleCount]; Array.Fill(_shade0,(byte)0x80); Array.Fill(_shade1,(byte)0x80); }
        else
        {
            // 801e8df0: each corner's wave argument is its distance from the centre, doubled or scaled by 3/5.
            _distance=new int[corners]; bool slow=mode==BattleEntryMode.Ripple;
            for (index=0;index<corners;index++)
            {
                int x=_px[index/3]+_localX[index], y=_py[index/3]+_localY[index], root=(int)Math.Sqrt((double)x*x+(double)y*y);
                _distance[index]=slow?root*2:root*3/5;
            }
            _brightness=0x80; _step=0x40; _depth=0x2000; _phase=slow?0x700:0; _amplitude=slow?0x400:0;
        }
        Present();
    }
    /// <summary>A standard piece or tile as the routine keeps it: position, angles and the two draw buffers' shades.</summary>
    public readonly record struct Piece(int X,int Y,int Z,short AngleX,short AngleY,short AngleZ,byte Shade0,byte Shade1);
    public Piece PieceAt(int index)=>Blend==BattleEntryBlend.Average?throw new InvalidOperationException("The wave routine has no pieces."):
        new(_px[index],_py[index],_pz[index],_rx.Length==0?(short)0:_rx[index],_ry.Length==0?(short)0:_ry[index],_rz.Length==0?(short)0:_rz[index],_shade0[index],_shade1[index]);
    private void Local(int corner,int x,int y,int u,int v) { _localX[corner]=(short)x; _localY[corner]=(short)y; U[corner]=u; V[corner]=v; }
    private static byte Saturate(int value)=>(byte)Math.Clamp(value,0,255);
    private static int Drag(int value)=>value-((value<0?value+15:value)>>4);

    /// <summary>One retail frame: flip the draw buffer, update, project, then age the clear colour.</summary>
    public void Advance()
    {
        Frame++; _buffer^=1;
        switch (Mode)
        {
            case BattleEntryMode.Encounter or BattleEntryMode.Scripted:
                var shades=_buffer==0?_shade0:_shade1;
                for (int index=0;index<TriangleCount;index++)
                {
                    if (_delay[index]>0) { _delay[index]--; continue; }
                    shades[index]=Saturate(shades[index]-6);
                    _px[index]+=_vx[index]>>16; _py[index]+=_vy[index]>>16; _pz[index]+=_vz[index]>>16;
                    _rx[index]+=_sx[index]; _ry[index]+=_sy[index]; _rz[index]+=_sz[index];
                    _vy[index]=Drag(_vy[index]); _vx[index]=Drag(_vx[index]); _vz[index]=Drag(_vz[index]); _vy[index]+=_gravity[index];
                }
                break;
            case BattleEntryMode.Zoom or BattleEntryMode.Fade:
                var tiles=_buffer==0?_shade0:_shade1;
                for (int index=0;index<TriangleCount;index++)
                {
                    tiles[index]=Saturate(tiles[index]-3);
                    if (Mode==BattleEntryMode.Zoom) _pz[index]-=0x40;
                }
                break;
            case BattleEntryMode.Ripple:
                _step++; _phase+=0xa0; _depth-=0x3c;
                if (Frame>=0x43) _brightness-=0x18; else _amplitude+=0x80;
                break;
            default:
                _step+=10; _amplitude+=0x600; _depth-=_step;
                if (Frame>=0x19) _brightness-=0x14;
                break;
        }
        Present();
        _clear[_buffer]=Saturate(_clear[_buffer]-12); Clear=_clear[_buffer];
    }

    private void Present()
    {
        Clear=_clear[_buffer];
        if (Blend==BattleEntryBlend.Average)
        {
            for (int index=0;index<TriangleCount;index++)
            {
                int corner=index*3, depth=0; bool drawn=true;
                for (int vertex=corner;vertex<corner+3;vertex++)
                {
                    int product=(Mode==BattleEntryMode.Ripple?Sin(_phase+_distance[vertex]):Cos(_distance[vertex]))*_amplitude;
                    if (product<0) product+=0xfff;
                    int z=_depth+(short)(product>>14);
                    Shade[vertex]=Saturate(_brightness+(product>>19));
                    drawn&=Project(vertex,_px[index]+_localX[vertex],_py[index]+_localY[vertex],z); depth+=z;
                }
                // 801e8c88 drops a triangle whose projection reported an error.
                Drawn[index]=drawn; Depth[index]=depth;
            }
            return;
        }
        bool standard=Blend==BattleEntryBlend.Opaque;
        var shades=_buffer==0?_shade0:_shade1;
        for (int index=0;index<TriangleCount;index++)
        {
            int corner=index*3;
            // 800b7210: a piece nearer than 40 is not drawn.
            if (_pz[index]<0x40) { Drawn[index]=false; continue; }
            Drawn[index]=true; int depth=0;
            // 8003f738 composes x * y * z in 4.12 fixed point.
            int sx=standard?Sin(_rx[index]):0, cx=standard?Cos(_rx[index]):4096, sy=standard?Sin(_ry[index]):0, cy=standard?Cos(_ry[index]):4096, sz=standard?Sin(_rz[index]):0, cz=standard?Cos(_rz[index]):4096;
            int m00=cy*cz>>12, m01=-(cy*sz>>12), m10=(cx*sz>>12)+((sx*sy>>12)*cz>>12), m11=(cx*cz>>12)-((sx*sy>>12)*sz>>12), m20=(sx*sz>>12)-((cx*sy>>12)*cz>>12), m21=(sx*cz>>12)+((cx*sy>>12)*sz>>12);
            for (int vertex=corner;vertex<corner+3;vertex++)
            {
                int x=_localX[vertex], y=_localY[vertex];
                int z=_pz[index]+(m20*x+m21*y>>12);
                Project(vertex,_px[index]+(m00*x+m01*y>>12),_py[index]+(m10*x+m11*y>>12),z);
                Shade[vertex]=shades[index]; depth+=z;
            }
            Depth[index]=depth;
        }
    }
    /// <summary>The perspective transform's divide: a depth of half the projection distance or less saturates the
    /// quotient, and screen coordinates saturate at -400 and 3ff.</summary>
    private bool Project(int corner,int x,int y,int z)
    {
        bool valid=z*2>Projection;
        float scale=valid?(float)Projection/z:0x1ffff/65536f;
        X[corner]=Math.Clamp(CentreX+x*scale,-1024,1023); Y[corner]=Math.Clamp(CentreY+y*scale,-1024,1023);
        return valid;
    }
}
