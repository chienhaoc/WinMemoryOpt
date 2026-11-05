using System;
using System.IO;
using System.Web.Script.Serialization;

namespace WinMemoryOpt.Core
{
    public sealed class PolicyRecord
    {
        public int Version { get; set; } = 1;
        public string State { get; set; } = "";
        public string Reason { get; set; } = "";
        public int Rounds { get; set; }
        public string EventId { get; set; } = "";
        public DateTime RecordedUtc { get; set; }
    }

    public sealed class PolicyJournal
    {
        public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinMemoryOpt", "pressure-state.json");
        private readonly string _path;
        public PolicyJournal(string path) { _path = path; }

        // Stored records are diagnostic only. A restart always requires fresh recovery.
        public bool TryRead(out PolicyRecord? record)
        {
            record = null;
            try
            {
                if (!File.Exists(_path)) return true;
                var serializer = new JavaScriptSerializer();
                string json = File.ReadAllText(_path);
                var fields = serializer.DeserializeObject(json) as System.Collections.Generic.IDictionary<string, object>;
                if (fields == null || !fields.ContainsKey("Version") || !(fields["Version"] is int) ||
                    !fields.ContainsKey("State") || !(fields["State"] is string) ||
                    !fields.ContainsKey("Reason") || !(fields["Reason"] is string) ||
                    !fields.ContainsKey("Rounds") || !(fields["Rounds"] is int) ||
                    !fields.ContainsKey("RecordedUtc") ||
                    (fields.ContainsKey("EventId") && !(fields["EventId"] is string)))
                    throw new InvalidDataException("Incomplete policy record");
                record = serializer.Deserialize<PolicyRecord>(json);
                if (record == null || record.Version != 1 || !Enum.TryParse(record.State, false, out PressureState state) ||
                    !Enum.IsDefined(typeof(PressureState), state) || record.Reason == null || record.Reason.Length > 1024 ||
                    record.Rounds < 0 || record.Rounds > PressurePolicy.MaximumRounds || record.EventId == null ||
                    (record.EventId.Length > 0 && !Guid.TryParseExact(record.EventId, "N", out _)) || record.RecordedUtc == default(DateTime))
                    throw new InvalidDataException("Invalid policy record");
                return true;
            }
            catch { record = null; return false; }
        }

        public bool TryWrite(PressurePolicy policy)
        {
            string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string directory = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                var record = new PolicyRecord { State = policy.State.ToString(), Reason = policy.Reason, Rounds = policy.Rounds, EventId = policy.EventId, RecordedUtc = DateTime.UtcNow };
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(new JavaScriptSerializer().Serialize(record));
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
