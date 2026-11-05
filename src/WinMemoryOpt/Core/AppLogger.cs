using System;
using System.IO;

namespace WinMemoryOpt.Core
{
    public static class AppLogger
    {
        public static string LogPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinMemoryOpt", "memory_opt.log");
        private static readonly object Sync = new object();
        private static volatile bool _writeFailed;
        public static bool WriteFailed => _writeFailed;

        public static void Log(string level, string message)
        {
            lock (Sync) { if (!TryWrite(LogPath, level, message)) _writeFailed = true; }
        }

        // Explicit path allows tests to exercise errors without touching the application log.
        public static bool TryWrite(string path, string level, string message)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (File.Exists(path) && new FileInfo(path).Length > 2 * 1024 * 1024)
                {
                    string backup = path + ".bak";
                    if (File.Exists(backup)) File.Replace(path, backup, null);
                    else File.Move(path, backup);
                }
                string timestamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", System.Globalization.CultureInfo.InvariantCulture);
                File.AppendAllText(path, $"[{timestamp}] [{level}] {message}{Environment.NewLine}", System.Text.Encoding.UTF8);
                return true;
            }
            catch { return false; }
        }
    }
}
