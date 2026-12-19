using System.Windows.Media;

namespace StickyTodo;

public enum TimerState { Idle, Running, Paused, Overtime }

/// <summary>UI-independent focus-timer state. Time comes from an injectable clock so no real waiting is needed in checks.</summary>
public sealed class TimerSession
{
    public const int DefaultMinutes = 25, MinMinutes = 1, MaxMinutes = 180;

    readonly Func<DateTime> _clock;
    DateTime _segmentStart;
    TimeSpan _accumulated;
    int _minutes = DefaultMinutes;

    public TimerSession(Func<DateTime>? clock = null) => _clock = clock ?? (() => DateTime.UtcNow);

    public TimerState State { get; private set; } = TimerState.Idle;
    public event Action? Finished;

    public int Minutes
    {
        get => _minutes;
        set => _minutes = Math.Clamp(value, MinMinutes, MaxMinutes);
    }

    public TimeSpan Duration => TimeSpan.FromMinutes(_minutes);

    // Time spent in the current phase: counting down towards Duration (Running/Paused) or up past it (Overtime).
    TimeSpan PhaseElapsed => State switch
    {
        TimerState.Running => _accumulated + (_clock() - _segmentStart),
        TimerState.Overtime => _clock() - _overtimeStart,
        _ => _accumulated
    };

    public TimeSpan Remaining => State is TimerState.Running or TimerState.Paused
        ? TimeSpan.FromTicks(Math.Max(0, (Duration - PhaseElapsed).Ticks))
        : State == TimerState.Idle ? Duration : TimeSpan.Zero;

    public TimeSpan Overtime => State == TimerState.Overtime ? PhaseElapsed : TimeSpan.Zero;

    // Fraction of the focus time that has elapsed, 0 (start) to 1 (finished).
    public double Progress => State == TimerState.Idle ? 0
        : State == TimerState.Overtime ? 1
        : Math.Clamp(PhaseElapsed.TotalSeconds / Duration.TotalSeconds, 0, 1);

    public void Start()
    {
        if (State is not (TimerState.Idle or TimerState.Overtime)) return;
        _accumulated = TimeSpan.Zero;
        _segmentStart = _clock();
        State = TimerState.Running;
    }

    public void Pause()
    {
        if (State != TimerState.Running) return;
        Tick();
        if (State != TimerState.Running) return;
        _accumulated = PhaseElapsed;
        State = TimerState.Paused;
    }

    public void Resume()
    {
        if (State != TimerState.Paused) return;
        _segmentStart = _clock();
        State = TimerState.Running;
    }

    public void Stop()
    {
        State = TimerState.Idle;
        _accumulated = TimeSpan.Zero;
    }

    /// <summary>Evaluates the clock; switches to Overtime (once) when the focus time has run out.</summary>
    public void Tick()
    {
        if (State != TimerState.Running) return;
        var elapsed = PhaseElapsed;
        if (elapsed < Duration) return;
        // Overtime counts up from zero, starting at the moment the countdown reached zero.
        _overtimeStart = _segmentStart + (Duration - _accumulated);
        State = TimerState.Overtime;
        Finished?.Invoke();
    }

    DateTime _overtimeStart;

    public static readonly Color PaleGreen = Color.FromRgb(0xF1, 0xFA, 0xEE), Green = Color.FromRgb(0x7B, 0xC9, 0x6F),
        Yellow = Color.FromRgb(0xF5, 0xE6, 0x63), Orange = Color.FromRgb(0xF5, 0xA7, 0x42), Red = Color.FromRgb(0xE5, 0x53, 0x3D);

    /// <summary>Near-white green → green (25%) → yellow (50%) → orange (75%) → red across progress 0..1.</summary>
    public static Color ColorFor(double progress)
    {
        Color[] stops = [PaleGreen, Green, Yellow, Orange, Red];
        var p = double.IsFinite(progress) ? Math.Clamp(progress, 0, 1) * (stops.Length - 1) : 0;
        var i = Math.Min((int)p, stops.Length - 2);
        var t = p - i;
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * t);
        return Color.FromRgb(Mix(stops[i].R, stops[i + 1].R), Mix(stops[i].G, stops[i + 1].G), Mix(stops[i].B, stops[i + 1].B));
    }
}
