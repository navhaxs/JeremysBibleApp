using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace MyBibleApp.Helpers;

/// <summary>
/// In-memory trace of touch, fling and window-compensation events, switched on from Debug Logs.
/// It has its own buffer rather than using the 200-line debug log: a burst of swipes produces hundreds
/// of lines a second. Call sites check <see cref="Enabled"/> before building their message so the
/// cost is one bool read when off. Lines are stamped with milliseconds since the trace was enabled.
/// </summary>
public static class ScrollTrace
{
    private const int Capacity = 30000;

    private static readonly object Gate = new();
    private static readonly Queue<string> Lines = new();
    private static readonly Stopwatch Clock = new();
    private static volatile bool _enabled;
    private static int _nextViewId;

    public static bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            lock (Gate)
            {
                if (value) Clock.Restart();
                _enabled = value;
            }
        }
    }

    /// <summary>Lines dropped off the front because the buffer was full.</summary>
    public static int Dropped { get; private set; }

    public static int Count
    {
        get { lock (Gate) return Lines.Count; }
    }

    /// <summary>A small id so lines from different tabs' views can be told apart.</summary>
    public static int NextViewId() => Interlocked.Increment(ref _nextViewId);

    public static void Add(string message)
    {
        if (!_enabled) return;
        lock (Gate)
        {
            if (Lines.Count >= Capacity)
            {
                Lines.Dequeue();
                Dropped++;
            }
            Lines.Enqueue($"{Clock.ElapsedMilliseconds,7} {message}");
        }
    }

    public static string Snapshot()
    {
        lock (Gate)
        {
            var sb = new StringBuilder(Lines.Count * 80);
            if (Dropped > 0) sb.Append("(").Append(Dropped).Append(" older lines dropped)\n");
            foreach (var line in Lines) sb.Append(line).Append('\n');
            return sb.ToString();
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            Lines.Clear();
            Dropped = 0;
            Clock.Restart();
        }
    }
}
