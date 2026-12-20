using System.Diagnostics;

namespace Frostbar.Platform.Infrastructure;

/// <summary>
/// Diagnostics "frame-trace": what the UI thread did as a panel opened, moment by moment (2026-11-20: a refresh missed
/// at the second step of every opening of the Notification Center, on the old curve and the new): the panel made and
/// shown, the display clock's waking for each step, the step itself, the pieces of glass placed. Milliseconds on the
/// QPC clock, as the runner's films are. Nothing is noted while it is off.
/// </summary>
public static class FrameTrace
{
    static readonly object Gate = new();
    static List<Entry>? _notes;

    /// <summary>Something done: when it began (QPC ms), what, how long it took (ms), and a step's progress (else NaN).</summary>
    public readonly record struct Entry(double Ms, string What, double Took, double T);

    public static bool On => _notes != null;

    public static void Start() { lock (Gate) _notes = new(); }

    /// <summary>The notes since it started or was last taken; <paramref name="stop"/>: nothing more is noted.</summary>
    public static List<Entry> Take(bool stop)
    {
        lock (Gate)
        {
            var taken = _notes ?? new();
            _notes = stop ? null : new();
            return taken;
        }
    }

    public static double Ms(long timestamp) => timestamp * 1000.0 / Stopwatch.Frequency;

    /// <summary>Notes <paramref name="what"/> from <paramref name="start"/> (a Stopwatch timestamp) to now.</summary>
    public static void Note(string what, long start, double t = double.NaN)
    {
        if (_notes == null) return;
        Note(what, start, Stopwatch.GetTimestamp(), t);
    }

    /// <summary>Notes <paramref name="what"/> from <paramref name="start"/> to <paramref name="end"/> (Stopwatch timestamps).</summary>
    public static void Note(string what, long start, long end, double t = double.NaN)
    {
        if (_notes == null) return;
        lock (Gate) _notes?.Add(new Entry(Ms(start), what, Ms(end - start), t));
    }
}
