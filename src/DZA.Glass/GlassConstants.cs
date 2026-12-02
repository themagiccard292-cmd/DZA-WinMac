using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DZA.Glass;

[InlineArray(8)]
public struct TileArray
{
    private Vector4 _element0;
}

/// <summary>
/// Mirrors the HLSL <c>GlassParams</c> constant buffer exactly (14 x float4 = 224 bytes). Fields are grouped
/// into 16-byte registers so there is no implicit HLSL packing to get wrong.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct GlassConstants
{
    public Vector2 ViewSize;
    public Vector2 MonitorSize;
    public Vector2 WindowOrigin;
    public float TimeSeconds;
    public float Dark;
    public Vector4 Panel;                // x, y, width, height
    public float CornerRadius;
    public float Refraction;
    public float Dispersion;
    public float BlurLod;
    public Vector2 Cursor;
    public float CursorInfluence;
    public float BackdropMode;
    public float TileCount;
    public float Bezel;
    public float ShadowSize;
    public float Transparency;
    public TileArray Tiles;              // x = cx, y = cy, z = half size, w = hover

    public const int SizeInBytes = 224;
}

public enum BackdropMode
{
    /// <summary>Our own procedural wallpaper. Exact: no pixels of other applications are involved.</summary>
    OwnWallpaper = 0,

    /// <summary>GPU copy of the desktop (opt-in, privacy toggle). Never leaves the GPU.</summary>
    DesktopSample = 1,

    /// <summary>No backdrop access; tinted translucency. Used for the Reduced quality tier and fallbacks.</summary>
    ReducedTint = 2,
}
