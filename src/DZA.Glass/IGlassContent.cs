namespace DZA.Glass;

/// <summary>What a <see cref="GlassWindow"/> draws. Implemented by the Dock, menu bar, Control Center, etc.</summary>
public interface IGlassContent
{
    /// <summary>
    /// Called on the render thread once per frame. Fill panel/tile/cursor fields of <paramref name="constants"/>.
    /// Return true while an animation is still running (another frame is needed), false once settled.
    /// </summary>
    bool Update(double dtSeconds, double timeSeconds, ref GlassConstants constants);

    /// <summary>Pointer position in window pixels. May be called from the UI thread.</summary>
    void PointerMoved(float x, float y);

    void PointerLeft();

    /// <summary>Optional icon atlas bound for the shader (Dock). Null when the content draws no icons.</summary>
    IconAtlas? Atlas => null;

    /// <summary>Optional text/glyph overlay bound for the shader (menu bar, Spotlight, ...).</summary>
    OverlayTexture? Overlay => null;

    /// <summary>False for window areas that must let clicks fall through to what is underneath (UI thread).</summary>
    bool HitTest(float x, float y) => true;

    /// <summary>A character typed into an activatable window (UI thread).</summary>
    void KeyChar(char c)
    {
    }

    /// <summary>A virtual key pressed in an activatable window (UI thread).</summary>
    void KeyDown(int virtualKey)
    {
    }

    /// <summary>Mouse wheel turned over the window; positive = away from the user (UI thread).</summary>
    void PointerWheel(int delta)
    {
    }

    /// <summary>Mouse button pressed over the window (UI thread).</summary>
    void PointerDown(float x, float y, PointerButton button)
    {
    }

    /// <summary>Mouse button released (UI thread). Called for the window that captured the press even if the pointer left it.</summary>
    void PointerUp(float x, float y, PointerButton button)
    {
    }
}

public enum PointerButton
{
    Left,
    Right,
}
