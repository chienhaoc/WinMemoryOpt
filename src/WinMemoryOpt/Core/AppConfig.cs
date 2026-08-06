using System;
using System.IO;
using System.Web.Script.Serialization;

namespace WinMemoryOpt.Core
{
    public class AppConfig
    {
        public int Threshold { get; set; } = 80;
        public string Mode { get; set; } = "Auto";
        public int EventLogDays { get; set; } = 7;
        public int PollIntervalSeconds { get; set; } = 5;

        public static string ConfigPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinMemoryOpt", "config.json");

        public static AppConfig Load()
        {
            try
            {
                string path = ConfigPath;
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    AppConfig config = serializer.Deserialize<AppConfig>(json);
                    if (config != null) return config;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("WARN", "Failed to load config.json, using defaults: " + ex.Message);
            }

            AppConfig defaultConfig = new AppConfig();
            defaultConfig.Save();
            return defaultConfig;
        }

        public void Save()
        {
            try
            {
                string path = ConfigPath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                string json = serializer.Serialize(this);
                File.WriteAllText(path, json);
            }
            catch (Exception ex)
            {
                AppLogger.Log("ERROR", "Failed to save config.json: " + ex.Message);
            }
        }
    }
}
