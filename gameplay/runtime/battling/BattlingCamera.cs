// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno.Battling;

/// <summary>The fight camera 800796b8(P1, P2), run once per frame after the fight update in program states 1 and 5
/// (80085bf8, 80085d2c). Eye is 8009871c, the look-at reference 8009867c. All arithmetic is the retail integer
/// arithmetic; divisions truncate toward zero.</summary>
public sealed class BattlingCamera
{
    /// <summary>The arena circle radius the eye is kept inside (800799d4).</summary>
    public const int EyeRadius=0x3a00;
    public BattlingVector Eye, Reference;
    /// <summary>8009290c: +0x400 or -0x400, the side of the fighter line the eye stays on.</summary>
    public int Side=0x400;
    /// <summary>800928f4: 1 while the eye is on the -0x400 side. The pad routine mirrors its control angle on it.</summary>
    public bool Mirrored;
    /// <summary>8009287c: the easing divisor of this frame. The routine stores 100 for the next frame; other code
    /// lowers it for one frame.</summary>
    public byte Divisor=100;
    /// <summary>80092934 and 8009284c as this routine stores them: the bearing from P2 to P1 and their XZ distance.</summary>
    public int Bearing, DistanceXZ;

    /// <summary>
    /// bearing = atan2(P1.x - P2.x, P1.z - P2.z); reference = midpoint of the fighters with Y - 0xa0, written
    /// without easing. L = 2 * distance3D / 3 + 0xc0. The two candidate points reference + (sin, cos)(bearing -/+
    /// 0x400) * L >> 12 are compared by their XZ length from the eye (80088754 adds only X and Z squares): the eye
    /// takes the +0x400 side only when that point is strictly nearer. The wanted eye is that side's point with
    /// Y = reference.Y - (min(distance3D / 4, 0x300) + 0x40). X and Z move by (wanted - eye) / divisor, limited by
    /// the wall routine 800828f8 with radius 0x3a00; then the wanted Y is raised to at least 0x100 above the
    /// terrain under the new eye (Y is down) and Y moves by (wanted - eye) / divisor.
    /// <para>staleY is the word the wall routine reads from its own frame without writing it (see
    /// BattlingTerrain.WallSlide); here it is whatever the preceding fight update left on the stack.</para>
    /// </summary>
    private (int Bearing, int Reach, int Lift) AimBetween(in BattlingVector first, in BattlingVector second, BattlingArctangent arctangent)
    {
        int bearing=arctangent.Atan2(unchecked(first.X-second.X),unchecked(first.Z-second.Z));
        int distance=BattlingMath.Distance(in first,in second);
        Reference.X=Half(unchecked(first.X+second.X));
        Reference.Y=unchecked(Half(unchecked(first.Y+second.Y))-0xa0);
        Reference.Z=Half(unchecked(first.Z+second.Z));
        int reach=unchecked(distance*2/3+0xc0);
        var near=new BattlingVector(Offset(Reference.X,BattlingMath.Sin(bearing-0x400),reach)-Eye.X,0,Offset(Reference.Z,BattlingMath.Cos(bearing-0x400),reach)-Eye.Z);
        var far=new BattlingVector(Offset(Reference.X,BattlingMath.Sin(bearing+0x400),reach)-Eye.X,0,Offset(Reference.Z,BattlingMath.Cos(bearing+0x400),reach)-Eye.Z);
        if (BattlingMath.LengthXZ(in far)<BattlingMath.LengthXZ(in near)) { Side=0x400; Mirrored=false; }
        else { Side=-0x400; Mirrored=true; }
        int lift=Math.Min(distance/4,0x300);
        return (bearing,reach,lift);
    }

    public void Update(in BattlingVector first, in BattlingVector second, BattlingTerrain terrain, BattlingArctangent arctangent, int staleY)
    {
        if (Divisor==0) throw new InvalidOperationException("The camera easing divisor is zero.");
        DistanceXZ=BattlingMath.DistanceXZ(in first,in second);
        var (bearing,reach,lift)=AimBetween(in first,in second,arctangent);
        Bearing=bearing;
        int wantedY=unchecked(Reference.Y-(lift+0x40));
        int divisor=Divisor;
        var step=new BattlingVector((Offset(Reference.X,BattlingMath.Sin(bearing+Side),reach)-Eye.X)/divisor,0,(Offset(Reference.Z,BattlingMath.Cos(bearing+Side),reach)-Eye.Z)/divisor);
        BattlingTerrain.WallSlide(in Eye,ref step,EyeRadius,staleY);
        Eye.X=unchecked(Eye.X+step.X); Eye.Z=unchecked(Eye.Z+step.Z);
        int ground=unchecked(terrain.Height(in Eye,false,out _)-0x100);
        if (ground<wantedY) wantedY=ground;
        Eye.Y=unchecked(Eye.Y+(wantedY-Eye.Y)/divisor);
        Divisor=100;
    }

    /// <summary>[80092774]: the eye's lift above the reference besides the distance term; the round's camera init
    /// 800831c8 stores 0x40 (8008328c) and nothing else writes it.</summary>
    public int Lift=0x40;

    /// <summary>
    /// 80083738(P1, P2): the script machine's follow camera (8007099c mode 0, the tutorial and the scripted event).
    /// Bearing, reference, reach and side as <see cref="Update"/>; the wanted eye is the side's point with Y = reference.Y -
    /// lift - min(distance / 4, 0x300), raised to at least 0x100 above the terrain under that wanted point; the eye
    /// moves by (wanted - eye) / divisor on all three axes, limited by the wall routine with radius 0x3d00; the divisor
    /// then returns to 100.
    /// </summary>
    public void Follow(in BattlingVector first, in BattlingVector second, BattlingTerrain terrain, BattlingArctangent arctangent, int staleY)
    {
        if (Divisor==0) throw new InvalidOperationException("The camera easing divisor is zero.");
        var (bearing,reach,lift)=AimBetween(in first,in second,arctangent);
        var wanted=new BattlingVector(Offset(Reference.X,BattlingMath.Sin(bearing+Side),reach),unchecked(Reference.Y-Lift-lift),Offset(Reference.Z,BattlingMath.Cos(bearing+Side),reach));
        int ground=unchecked(terrain.Height(in wanted,false,out _)-0x100);
        if (ground<wanted.Y) wanted.Y=ground;
        int divisor=Divisor;
        var step=new BattlingVector(unchecked(wanted.X-Eye.X)/divisor,unchecked(wanted.Y-Eye.Y)/divisor,unchecked(wanted.Z-Eye.Z)/divisor);
        Bearing=bearing;
        BattlingTerrain.WallSlide(in Eye,ref step,0x3d00,staleY);
        Divisor=100;
        Eye.X=unchecked(Eye.X+step.X); Eye.Y=unchecked(Eye.Y+step.Y); Eye.Z=unchecked(Eye.Z+step.Z);
    }

    private static int Half(int sum) => PsxMath.Half(sum);
    private static int Offset(int origin, int unit, int reach)=>unchecked(origin+(unit*reach>>12));
}
