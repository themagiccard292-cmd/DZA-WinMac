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
}
