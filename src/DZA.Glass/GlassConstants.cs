using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DZA.Glass;

[InlineArray(16)]
public struct TileArray
{
    private Vector4 _element0;
}

[InlineArray(4)]
public struct HighlightArray
{
    private Vector4 _element0;
}

/// <summary>
/// Mirrors the HLSL <c>GlassParams</c> constant buffer exactly (48 x float4 = 768 bytes). Fields are grouped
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
    public TileArray TileState;          // x = has icon, y = running, z = active, w = icon atlas slot
    public float Complexity;             // 0 = Performance, 1 = Standard, 2 = Maximum (see GlassComplexity)
    public float DpiScale;
    public float Pad1;
    public float Pad2;
    public Vector4 OverlayRect;          // x, y, width, height of the overlay texture in window pixels (width 0 = none)
    public HighlightArray Highlights;    // x, y, width, height of hover/selection pills in window pixels
    public HighlightArray HighlightStyle; // x = corner radius, y = opacity (0 = off)

    public const int SizeInBytes = 768;
    public const int MaxTiles = 16;
}

/// <summary>Shader cost tier. Performance: one backdrop tap, no dispersion; Standard: full look; Maximum adds reflections.</summary>
public enum GlassComplexity
{
    Performance = 0,
    Standard = 1,
    Maximum = 2,
}

public enum BackdropMode
{
    /// <summary>Our own procedural wallpaper. Exact: no pixels of other applications are involved.</summary>
    OwnWallpaper = 0,

    /// <summary>GPU copy of the desktop (opt-in, privacy toggle). Never leaves the GPU.</summary>
    DesktopSample = 1,

    /// <summary>No backdrop access; tinted translucency. Used for the Reduced quality tier and fallbacks.</summary>
    ReducedTint = 2,

    /// <summary>The user's own wallpaper image (read from its file, never captured from the screen). Falls back to <see cref="OwnWallpaper"/> until loaded.</summary>
    WallpaperImage = 3,
}
