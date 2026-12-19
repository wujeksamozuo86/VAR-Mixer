using System;
using System.Collections.Concurrent;
using System.Linq;

namespace PulseRoute;

public static class DiagnosticLog
{
    private static readonly ConcurrentQueue<string> Entries = new();
    public static void Add(string message)
    {
        Entries.Enqueue($"{DateTime.Now:HH:mm:ss}  {message}");
        while (Entries.Count > 200 && Entries.TryDequeue(out _)) { }
    }
    public static string[] Snapshot() => Entries.ToArray().Reverse().ToArray();
}
