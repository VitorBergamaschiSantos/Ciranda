namespace Ciranda.App.Wheel;

/// <summary>
/// Damped spring (mass 1). Defaults match the spec: stiffness ~420, damping ~32 (ζ ≈ 0.78, a small overshoot).
/// Integrated with semi-implicit Euler in fixed sub-steps so it is stable at 30–240 Hz.
/// </summary>
public sealed class Spring
{
    private const double SubStep = 1.0 / 480;

    public Spring(double value = 0, double stiffness = 420, double damping = 32)
    {
        Value = value;
        Target = value;
        Stiffness = stiffness;
        Damping = damping;
    }

    public double Value { get; set; }

    public double Velocity { get; set; }

    public double Target { get; set; }

    public double Stiffness { get; set; }

    public double Damping { get; set; }

    public bool IsAtRest => Math.Abs(Velocity) < 1e-3 && Math.Abs(Value - Target) < 5e-4;

    /// <summary>Jumps straight to <paramref name="value"/> with no motion.</summary>
    public void Snap(double value)
    {
        Value = value;
        Target = value;
        Velocity = 0;
    }

    /// <summary>Adds an impulse (used for the confirm "pulse").</summary>
    public void Kick(double velocity) => Velocity += velocity;

    public void Step(double dt)
    {
        if (IsAtRest)
        {
            Value = Target;
            Velocity = 0;
            return;
        }

        dt = Math.Min(dt, 1.0 / 20); // never explode after a stall
        while (dt > 0)
        {
            double h = Math.Min(SubStep, dt);
            double force = (-Stiffness * (Value - Target)) - (Damping * Velocity);
            Velocity += force * h;
            Value += Velocity * h;
            dt -= h;
        }
    }
}

/// <summary>A time-based tween (for fades and colour crossfades, where a spring would overshoot).</summary>
public sealed class Tween
{
    private double _from;
    private double _to;
    private double _elapsed;
    private double _duration;
    private Func<double, double> _ease = Ease.OutCubic;

    public Tween(double value = 0)
    {
        Value = value;
        _from = value;
        _to = value;
    }

    public double Value { get; private set; }

    public double Target => _to;

    public bool IsDone => _elapsed >= _duration;

    public void Start(double to, double durationSeconds, Func<double, double>? ease = null)
    {
        _from = Value;
        _to = to;
        _elapsed = 0;
        _duration = Math.Max(1e-6, durationSeconds);
        _ease = ease ?? Ease.OutCubic;
        if (durationSeconds <= 0)
        {
            Value = to;
            _elapsed = _duration;
        }
    }

    public void Snap(double value)
    {
        Value = value;
        _from = value;
        _to = value;
        _elapsed = _duration = 1;
    }

    public void Step(double dt)
    {
        if (IsDone)
        {
            Value = _to;
            return;
        }

        _elapsed += dt;
        double t = Math.Clamp(_elapsed / _duration, 0, 1);
        Value = _from + ((_to - _from) * _ease(t));
    }
}

public static class Ease
{
    public static double OutCubic(double t) => 1 - Math.Pow(1 - t, 3);

    public static double InCubic(double t) => t * t * t;

    public static double InOutSine(double t) => -(Math.Cos(Math.PI * t) - 1) / 2;

    public static double Linear(double t) => t;
}
