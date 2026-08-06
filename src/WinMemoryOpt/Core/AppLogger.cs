using System;
using System.IO;

namespace WinMemoryOpt.Core
{
    public static class AppLogger
    {
        public static string LogPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinMemoryOpt", "memory_opt.log");

        private static readonly object _lock = new object();

        public static void Log(string level, string message)
        {
            lock (_lock)
            {
                try
                {
                    var dir = Path.GetDirectoryName(LogPath);
                    if (dir != null && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    if (File.Exists(LogPath))
                    {
                        FileInfo fi = new FileInfo(LogPath);
                        if (fi.Length > 2 * 1024 * 1024) // 2MB
                        {
                            string bakPath = LogPath + ".bak";
                            if (File.Exists(bakPath))
                            {
                                File.Delete(bakPath);
                            }
                            File.Move(LogPath, bakPath);
                        }
                    }

                    string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    string logLine = $"[{timestamp}] [{level}] {message}{Environment.NewLine}";
                    File.AppendAllText(LogPath, logLine, System.Text.Encoding.UTF8);
                }
                catch
                {
                    // Fail silently
                }
            }
        }
    }
}
