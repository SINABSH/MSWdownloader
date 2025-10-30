using System;
using System.Collections.Generic;

namespace MSWdownloader
{
    public static class Logger
    {
        private static readonly object _sync = new object();
        private static readonly List<string> _logs = new List<string>();

        public static event Action<string>? OnLog;

        public static void Log(string message)
        {
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}";
            lock (_sync)
            {
                _logs.Add(line);
            }
            try
            {
                OnLog?.Invoke(line);
            }
            catch { }
        }

        public static IReadOnlyList<string> GetAll()
        {
            lock (_sync)
            {
                return _logs.ToArray();
            }
        }

        public static void Clear()
        {
            lock (_sync) { _logs.Clear(); }
            try { OnLog?.Invoke("[Logs cleared]"); } catch { }
        }
    }
}
