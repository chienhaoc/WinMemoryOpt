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
        // Missing in old configurations: require an explicit choice.
        public bool AutomaticEnabled { get; set; } = false;
        public PressurePolicyOptions Policy { get; set; } = new PressurePolicyOptions();
        [ScriptIgnore]
        public string LoadNotice { get; private set; } = "";

        public static string ConfigPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinMemoryOpt", "config.json");

        public static AppConfig Load()
        {
            return ApplyGate(LoadFrom(ConfigPath, true), new AutomationGate(AutomationGate.DefaultPath));
        }

        public static AppConfig ApplyGate(AppConfig config, AutomationGate gate)
        {
            if (config.AutomaticEnabled && !gate.IsEnabled())
            {
                config.AutomaticEnabled = false;
                config.LoadNotice = "Automatic monitoring is off because its separate enable record is missing, invalid or disabled. Enable it explicitly after checking settings.";
            }
            return config;
        }

        public static AppConfig LoadFrom(string path, bool logErrors = false)
        {
            try
            {
                if (!File.Exists(path))
                    return new AppConfig { LoadNotice = "New configuration: automatic monitoring is off until enabled." };
                string json = File.ReadAllText(path);
                var serializer = new JavaScriptSerializer();
                var fields = serializer.DeserializeObject(json) as System.Collections.Generic.IDictionary<string, object>;
                var config = serializer.Deserialize<AppConfig>(json);
                if (fields == null || config == null ||
                    (fields.ContainsKey("AutomaticEnabled") && !(fields["AutomaticEnabled"] is bool)) ||
                    (fields.ContainsKey("Threshold") && !(fields["Threshold"] is int)) ||
                    (fields.ContainsKey("PollIntervalSeconds") && !(fields["PollIntervalSeconds"] is int)) ||
                    (fields.ContainsKey("EventLogDays") && !(fields["EventLogDays"] is int)) ||
                    (fields.ContainsKey("Mode") && !(fields["Mode"] is string)) ||
                    (fields.ContainsKey("Policy") && !HasValidPolicyTypes(fields["Policy"])) || !config.IsValid())
                    throw new InvalidDataException("Invalid configuration values.");
                if (!fields.ContainsKey("AutomaticEnabled"))
                {
                    config.AutomaticEnabled = false;
                    config.LoadNotice = "Existing configuration migrated: automatic monitoring is off until explicitly enabled; the threshold and manual mode were retained.";
                }
                // Recovery is a fixed UX rule; migrate the former five-minute setting.
                config.Policy.RecoverySeconds = 30;
                return config;
            }
            catch (Exception ex)
            {
                if (logErrors) AppLogger.Log("WARN", "Failed to load configuration; automatic monitoring is off: " + ex.Message);
                return new AppConfig { LoadNotice = "Configuration could not be read or validated. Automatic monitoring is off; the original file was preserved." };
            }
        }

        private static bool HasValidPolicyTypes(object value)
        {
            var fields = value as System.Collections.Generic.IDictionary<string, object>;
            if (fields == null) return false;
            foreach (string key in new[] { "MaxRounds", "MaxTargets", "PressureSeconds", "ObservationSeconds", "RecoverySeconds", "CooldownSeconds", "MinimumImprovementMB", "CommitStopPercent" })
                if (fields.ContainsKey(key) && !(fields[key] is int)) return false;
            return true;
        }

        private bool IsValid() => Policy != null && Policy.IsValid() && Threshold >= 1 && Threshold <= 100 &&
            PollIntervalSeconds >= 1 && PollIntervalSeconds <= 10 && EventLogDays >= 1 && EventLogDays <= 365 &&
            Array.IndexOf(new[] { "Auto", "ProcessWorkingSet", "SystemStandbyList", "ModifiedPageList", "SystemWorkingSets" }, Mode) >= 0;

        public bool Save() => SaveTo(ConfigPath, true);

        public bool SaveTo(string path, bool logErrors = false)
        {
            string? temporary = null;
            try
            {
                if (!IsValid()) throw new InvalidDataException("Invalid configuration values.");
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                string json = new JavaScriptSerializer().Serialize(this);
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(json);
                    writer.Flush();
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
                return true;
            }
            catch (Exception ex)
            {
                if (logErrors) AppLogger.Log("ERROR", "Failed to save config.json: " + ex.Message);
                return false;
            }
            finally
            {
                if (temporary != null && File.Exists(temporary))
                    try { File.Delete(temporary); } catch { }
            }
        }
    }
}
