namespace DZA.Core.Animation;

/// <summary>
/// Damped harmonic oscillator integrated with a stable semi-implicit step, sub-stepped so large
/// frame times (e.g. after a stall) cannot explode. Frame-rate independent and allocation free.
/// Used for dock magnification, window overview and glass morphing.
/// </summary>
public struct Spring
{
    public double Value { get; set; }
    public double Velocity { get; set; }
    public double Target { get; set; }

    public Spring(double value)
    {
        Value = value;
        Target = value;
        Velocity = 0;
    }

    /// <param name="stiffness">Spring constant k (higher = snappier).</param>
    /// <param name="dampingRatio">1 = critically damped, &lt;1 = bouncy, &gt;1 = sluggish.</param>
    public void Step(double dtSeconds, double stiffness = 380, double dampingRatio = 0.72)
    {
        const double MaxSubstep = 1.0 / 240.0;
        dtSeconds = Math.Clamp(dtSeconds, 0, 0.1);
        var damping = 2 * dampingRatio * Math.Sqrt(stiffness);
        while (dtSeconds > 0)
        {
            var h = Math.Min(dtSeconds, MaxSubstep);
            var accel = stiffness * (Target - Value) - damping * Velocity;
            Velocity += accel * h;
            Value += Velocity * h;
            dtSeconds -= h;
        }
    }

    public readonly bool IsSettled(double positionEpsilon = 0.0005, double velocityEpsilon = 0.005) =>
        Math.Abs(Target - Value) < positionEpsilon && Math.Abs(Velocity) < velocityEpsilon;

    public void Snap()
    {
        Value = Target;
        Velocity = 0;
    }
}
