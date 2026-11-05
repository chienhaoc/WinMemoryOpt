using System;
using System.IO;
using System.Web.Script.Serialization;

namespace WinMemoryOpt.Core
{
    public sealed class AutomationGate
    {
        public sealed class Record { public int Version { get; set; } public bool Enabled { get; set; } }
        public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinMemoryOpt", "automation-gate.json");
        private readonly string _path;
        private readonly Func<bool, bool>? _writeOverride;
        private readonly Func<AppConfig, string, bool>? _saveOverride;
        public AutomationGate(string path) { _path = path; }
        public AutomationGate(string path, Func<bool, bool> write, Func<AppConfig, string, bool> save)
        { _path = path; _writeOverride = write ?? throw new ArgumentNullException(nameof(write)); _saveOverride = save ?? throw new ArgumentNullException(nameof(save)); }
        private bool WriteForTransaction(bool enabled) => _writeOverride == null ? TryWrite(enabled) : _writeOverride(enabled);
        private bool SaveForTransaction(AppConfig config, string path) => _saveOverride == null ? config.SaveTo(path) : _saveOverride(config, path);
        public bool IsEnabled()
        {
            try
            {
                if (!File.Exists(_path)) return false;
                var serializer = new JavaScriptSerializer();
                string json = File.ReadAllText(_path);
                var values = serializer.DeserializeObject(json) as System.Collections.Generic.IDictionary<string, object>;
                if (values == null || !values.ContainsKey("Version") || !(values["Version"] is int) ||
                    !values.ContainsKey("Enabled") || !(values["Enabled"] is bool)) return false;
                var record = serializer.Deserialize<Record>(json);
                return record != null && record.Version == 1 && record.Enabled;
            }
            catch { return false; }
        }
        public bool TryWrite(bool enabled)
        {
            string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string directory = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(new JavaScriptSerializer().Serialize(new Record { Version = 1, Enabled = enabled }));
                    writer.Flush(); stream.Flush(true);
                }
                if (File.Exists(_path)) File.Replace(temp, _path, null); else File.Move(temp, _path);
                return true;
            }
            catch { return false; }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
        }

        // Enable only when both records succeed. Disable writes the gate first, but also
        // attempts the main config if that write fails; either durable disable is sufficient.
        public bool TrySet(AppConfig config, string configPath, bool enabled)
        {
            if (!enabled)
            {
                bool gateSaved = WriteForTransaction(false);
                config.AutomaticEnabled = false;
                bool configSaved = SaveForTransaction(config, configPath);
                return gateSaved || configSaved;
            }
            // Invalidate any previously enabled gate before writing an enabled config.
            // If the final gate write fails, a failed config rollback must not revive
            // an older enabled gate on the next startup.
            if (!WriteForTransaction(false)) { config.AutomaticEnabled = false; return false; }
            config.AutomaticEnabled = true;
            if (SaveForTransaction(config, configPath) && WriteForTransaction(true)) return true;
            config.AutomaticEnabled = false;
            SaveForTransaction(config, configPath);
            return false;
        }
    }
}
