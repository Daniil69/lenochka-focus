using System;

sealed class FocusSession
{
    public string Task { get; private set; }
    public bool Paused { get; private set; }
    public bool Alerted { get; private set; }
    readonly long threshold;
    long started, carried;
    public FocusSession(long thresholdMs) { threshold = thresholdMs; }
    public void Start(string task, long now) { Task = task; started = now; carried = 0; Paused = Alerted = false; }
    public void Stop() { Task = null; carried = 0; Paused = Alerted = false; }
    public long Elapsed(long now) { return Task == null ? 0 : carried + (Paused ? 0 : Math.Max(0, now - started)); }
    public bool CheckAlert(long now)
    {
        if (Task == null || Paused || Alerted || Elapsed(now) < threshold) return false;
        Alerted = true;
        return true;
    }
    public void TogglePause(long now) { if (Task == null) return; if (Paused) started = now; else carried = Elapsed(now); Paused = !Paused; }
}
