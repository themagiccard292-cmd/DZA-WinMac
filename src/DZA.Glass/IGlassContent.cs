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
