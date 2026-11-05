using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Web.Script.Serialization;

namespace WinMemoryOpt.Core
{
    public sealed class FocusJournal
    {
        private sealed class Envelope
        {
            public int Version { get; set; }
            public List<FocusSnapshot>? Entries { get; set; }
        }
        private readonly string _path;
        public FocusJournal(string path) { _path = path; }

        private static bool ValidEntries(List<FocusSnapshot>? entries)
        {
            if (entries == null) return false;
            var identities = new HashSet<string>();
            foreach (var item in entries)
            {
                if (item == null || item.Pid <= 0 || item.StartUtcTicks <= 0 || item.StartUtcTicks > DateTime.MaxValue.Ticks ||
                    !Enum.IsDefined(typeof(ProcessPriorityClass), item.Priority) || (item.StateMask & ~item.ControlMask) != 0 ||
                    !identities.Add(item.Pid + ":" + item.StartUtcTicks)) return false;
            }
            return true;
        }

        private static bool ValidRawEntries(object? raw)
        {
            if (!(raw is object[] array)) return false;
            foreach (object entry in array)
            {
                var fields = entry as IDictionary<string, object>;
                if (fields == null) return false;
                foreach (string key in new[] { "Pid", "StartUtcTicks", "Priority", "ControlMask", "StateMask" })
                {
                    if (!fields.TryGetValue(key, out object value) || !(value is int || value is long)) return false;
                }
            }
            return true;
        }

        public bool TryRead(out List<FocusSnapshot>? entries)
        {
            entries = null;
            try
            {
                if (!File.Exists(_path)) { entries = new List<FocusSnapshot>(); return true; }
                string json = File.ReadAllText(_path);
                var serializer = new JavaScriptSerializer();
                object raw = serializer.DeserializeObject(json);
                if (raw is IDictionary<string, object> fields)
                {
                    if (!fields.TryGetValue("Version", out object version) || !(version is int v) || v != 1 ||
                        !fields.TryGetValue("Entries", out object rawEntries) || !ValidRawEntries(rawEntries)) return false;
                    var envelope = serializer.Deserialize<Envelope>(json);
                    entries = envelope?.Entries;
                }
                else
                {
                    // Legacy unversioned arrays are accepted only when every field is explicit.
                    if (!ValidRawEntries(raw)) return false;
                    entries = serializer.Deserialize<List<FocusSnapshot>>(json);
                }
                if (!ValidEntries(entries)) { entries = null; return false; }
                return true;
            }
            catch { entries = null; return false; }
        }
        public bool TryWrite(List<FocusSnapshot> entries)
        {
            if (!ValidEntries(entries)) return false;
            string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string directory = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(new JavaScriptSerializer().Serialize(new Envelope { Version = 1, Entries = entries }));
                    writer.Flush();
                    stream.Flush(true);
                }
                if (File.Exists(_path)) File.Replace(temp, _path, null); else File.Move(temp, _path);
                return true;
            }
            catch { return false; }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
        }
    }
}
