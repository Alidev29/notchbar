using System;

namespace NotchBar.Services;

public enum TimerKind { None, Simple, Pomodoro }
public enum PomodoroPhase { Focus, Break, LongBreak }

/// <summary>
/// A countdown, or a Pomodoro session (focus / short break × 4, then a long break).
/// Pure logic: the notch calls <see cref="Tick"/> once a second and shows the state.
/// </summary>
internal sealed class FocusTimer
{
    public const int Rounds = 4;

    public TimerKind Kind { get; private set; }
    public PomodoroPhase Phase { get; private set; }
    public int Round { get; private set; } = 1;
    public bool Paused { get; private set; }
    /// <summary>Length of the current countdown or phase.</summary>
    public TimeSpan Total { get; private set; }
    /// <summary>Minutes of the last simple timer, to offer "again".</summary>
    public int LastMinutes { get; private set; }

    /// <summary>What just happened, for the notch to announce; null while nothing new.</summary>
    public event Action<TimerEvent>? Alert;

    DateTime _endsAt;
    TimeSpan _left;
    int _focusMin, _breakMin;

    public bool Active => Kind != TimerKind.None;
    public bool IsBreak => Kind == TimerKind.Pomodoro && Phase != PomodoroPhase.Focus;

    public TimeSpan Left
    {
        get
        {
            if (!Active) return TimeSpan.Zero;
            if (Paused) return _left;
            var l = _endsAt - DateTime.Now;
            return l > TimeSpan.Zero ? l : TimeSpan.Zero;
        }
    }

    /// <summary>0 at the start, 1 at the end.</summary>
    public double Progress => !Active || Total <= TimeSpan.Zero ? 0 : Math.Clamp(1 - Left / Total, 0, 1);

    public void StartSimple(int minutes)
    {
        Kind = TimerKind.Simple;
        LastMinutes = minutes;
        Begin(TimeSpan.FromMinutes(minutes));
    }

    public void StartPomodoro(int focusMinutes, int breakMinutes)
    {
        Kind = TimerKind.Pomodoro;
        _focusMin = focusMinutes;
        _breakMin = breakMinutes;
        Round = 1;
        Phase = PomodoroPhase.Focus;
        Begin(TimeSpan.FromMinutes(focusMinutes));
    }

    void Begin(TimeSpan length)
    {
        Total = length;
        Paused = false;
        _endsAt = DateTime.Now + length;
    }

    public void Pause()
    {
        if (!Active || Paused) return;
        _left = Left;
        Paused = true;
    }

    public void Resume()
    {
        if (!Active || !Paused) return;
        _endsAt = DateTime.Now + _left;
        Paused = false;
    }

    public void AddMinute()
    {
        if (!Active) return;
        var one = TimeSpan.FromMinutes(1);
        Total += one;
        if (Paused) _left += one; else _endsAt += one;
    }

    public void Stop()
    {
        Kind = TimerKind.None;
        Paused = false;
    }

    /// <summary>Pomodoro: end the current phase now.</summary>
    public void Skip()
    {
        if (Kind == TimerKind.Pomodoro) Advance();
    }

    public void Tick()
    {
        if (Active && !Paused && DateTime.Now >= _endsAt) Advance();
    }

    void Advance()
    {
        if (Kind == TimerKind.Simple)
        {
            Kind = TimerKind.None;
            Alert?.Invoke(TimerEvent.Finished);
            return;
        }
        switch (Phase)
        {
            case PomodoroPhase.Focus when Round >= Rounds:
                Phase = PomodoroPhase.LongBreak;
                Begin(TimeSpan.FromMinutes(_breakMin * 3));
                Alert?.Invoke(TimerEvent.BreakStarted);
                break;
            case PomodoroPhase.Focus:
                Phase = PomodoroPhase.Break;
                Begin(TimeSpan.FromMinutes(_breakMin));
                Alert?.Invoke(TimerEvent.BreakStarted);
                break;
            case PomodoroPhase.Break:
                Round++;
                Phase = PomodoroPhase.Focus;
                Begin(TimeSpan.FromMinutes(_focusMin));
                Alert?.Invoke(TimerEvent.FocusStarted);
                break;
            default: // the long break is over: the session is done
                Kind = TimerKind.None;
                Alert?.Invoke(TimerEvent.SessionDone);
                break;
        }
    }
}

public enum TimerEvent { Finished, BreakStarted, FocusStarted, SessionDone }
