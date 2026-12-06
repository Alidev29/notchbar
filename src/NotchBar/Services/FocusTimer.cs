using System;

namespace NotchBar.Services;

public enum TimerKind { None, Simple, Pomodoro }
public enum PomodoroPhase { Focus, Break, LongBreak }

/// <summary>
/// A countdown, or a Pomodoro session (focus / short break × 4, then a long break).
/// Between Pomodoro phases it waits (<see cref="Waiting"/>) until the user starts the next one.
/// Pure logic: the notch calls <see cref="Tick"/> once a second and shows the state.
/// </summary>
internal sealed class FocusTimer
{
    public const int Rounds = 4;

    public TimerKind Kind { get; private set; }
    public PomodoroPhase Phase { get; private set; }
    public int Round { get; private set; } = 1;
    public bool Paused { get; private set; }
    /// <summary>Pomodoro: a phase ended; <see cref="Phase"/> is the next one, waiting for <see cref="StartNext"/>.</summary>
    public bool Waiting { get; private set; }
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
            if (Waiting) return Total;
            if (Paused) return _left;
            var l = _endsAt - DateTime.Now;
            return l > TimeSpan.Zero ? l : TimeSpan.Zero;
        }
    }

    /// <summary>0 at the start, 1 at the end.</summary>
    public double Progress => !Active || Waiting || Total <= TimeSpan.Zero ? 0 : Math.Clamp(1 - Left / Total, 0, 1);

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
        Waiting = false;
        _endsAt = DateTime.Now + length;
    }

    /// <summary>Pomodoro: start the phase that is waiting.</summary>
    public void StartNext()
    {
        if (Active && Waiting) Begin(Total);
    }

    /// <summary>Pomodoro: the next phase is ready; wait for the user.</summary>
    void Ready(PomodoroPhase phase, int minutes)
    {
        Phase = phase;
        Total = TimeSpan.FromMinutes(minutes);
        Paused = false;
        Waiting = true;
    }

    public void Pause()
    {
        if (!Active || Paused || Waiting) return;
        _left = Left;
        Paused = true;
    }

    public void Resume()
    {
        if (!Active || !Paused || Waiting) return;
        _endsAt = DateTime.Now + _left;
        Paused = false;
    }

    public void AddMinute()
    {
        if (!Active || Waiting) return;
        var one = TimeSpan.FromMinutes(1);
        Total += one;
        if (Paused) _left += one; else _endsAt += one;
    }

    public void Stop()
    {
        Kind = TimerKind.None;
        Paused = false;
        Waiting = false;
    }

    /// <summary>Pomodoro: end the current phase now (or pass over the one that is waiting).</summary>
    public void Skip()
    {
        if (Kind == TimerKind.Pomodoro) Advance();
    }

    public void Tick()
    {
        if (Active && !Paused && !Waiting && DateTime.Now >= _endsAt) Advance();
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
                Ready(PomodoroPhase.LongBreak, _breakMin * 3);
                Alert?.Invoke(TimerEvent.BreakReady);
                break;
            case PomodoroPhase.Focus:
                Ready(PomodoroPhase.Break, _breakMin);
                Alert?.Invoke(TimerEvent.BreakReady);
                break;
            case PomodoroPhase.Break:
                Round++;
                Ready(PomodoroPhase.Focus, _focusMin);
                Alert?.Invoke(TimerEvent.FocusReady);
                break;
            default: // the long break is over: the session is done
                Kind = TimerKind.None;
                Alert?.Invoke(TimerEvent.SessionDone);
                break;
        }
    }
}

public enum TimerEvent { Finished, BreakReady, FocusReady, SessionDone }
