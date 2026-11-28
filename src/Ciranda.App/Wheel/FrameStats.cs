using System.Globalization;

namespace Ciranda.App.Wheel;

/// <summary>Frame-interval statistics for the wheel (Ctrl+Shift+F12 overlay and the per-session log line).</summary>
public sealed class FrameStats
{
    private const int Window = 240;
    private readonly double[] _intervals = new double[Window];
    private readonly List<double> _session = new(1024);
    private readonly List<double> _handler = new(1024);
    private int _count;
    private int _next;

    public double LastMs { get; private set; }

    public void ResetSession()
    {
        _session.Clear();
        _handler.Clear();
    }

    public void Record(double intervalMs, double handlerMs)
    {
        if (intervalMs <= 0 || intervalMs > 1000)
        {
            return;
        }

        LastMs = intervalMs;
        _intervals[_next] = intervalMs;
        _next = (_next + 1) % Window;
        _count = Math.Min(_count + 1, Window);
        _session.Add(intervalMs);
        _handler.Add(handlerMs);
    }

    /// <summary>"16.6 ms · 60 fps · p95 17.2 · max 18.0" over the last few seconds.</summary>
    public string Overlay()
    {
        if (_count == 0)
        {
            return "—";
        }

        var recent = _intervals.Take(_count).ToArray();
        double avg = recent.Average();
        return string.Format(CultureInfo.InvariantCulture, "{0:0.0} ms · {1:0} fps · p95 {2:0.0} · máx {3:0.0}",
            LastMs, 1000 / avg, Percentile(recent, 0.95), recent.Max());
    }

    /// <summary>Summary of everything recorded since <see cref="ResetSession"/>.</summary>
    public SessionSummary Session()
    {
        if (_session.Count == 0)
        {
            return new SessionSummary(0, 0, 0, 0, 0, 0);
        }

        var a = _session.ToArray();
        return new SessionSummary(a.Length, 1000 / a.Average(), a.Average(), Percentile(a, 0.95), a.Max(), _handler.Count > 0 ? _handler.Average() : 0);
    }

    private static double Percentile(double[] values, double p)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        int index = (int)Math.Clamp(Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1);
        return sorted[index];
    }
}

public readonly record struct SessionSummary(int Frames, double AverageFps, double AverageMs, double P95Ms, double MaxMs, double AverageHandlerMs);
