using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace SlimeChiChiChi
{
    internal sealed class HistoryEntry
    {
        public DateTime Timestamp;
        public bool Deep;
        public long AvailBefore;
        public long AvailAfter;
        public long TrimmedBytes;
        public int ProcessCount;
        public double Seconds;

        public long AvailabilityDelta
        {
            get { return AvailAfter - AvailBefore; }
        }

        public static HistoryEntry FromResult(OptimizationResult result)
        {
            HistoryEntry entry = new HistoryEntry();
            entry.Timestamp = DateTime.Now;
            entry.Deep = result.Deep;
            entry.AvailBefore = (long)result.Before.AvailPhysical;
            entry.AvailAfter = (long)result.After.AvailPhysical;
            entry.TrimmedBytes = result.TrimmedBytes;
            entry.ProcessCount = result.ProcessCount;
            entry.Seconds = result.Seconds;
            return entry;
        }
    }

    internal static class HistoryStore
    {
        private static readonly object SyncRoot = new object();
        private static string _dataDirectory;

        private static string DataDirectory
        {
            get
            {
                if (!string.IsNullOrEmpty(_dataDirectory)) return _dataDirectory;
                string portable = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
                if (TryPrepareDirectory(portable))
                {
                    _dataDirectory = portable;
                    return _dataDirectory;
                }
                try
                {
                    string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    string local = Path.Combine(root, "SlimeChiChiChi");
                    if (TryPrepareDirectory(local))
                    {
                        _dataDirectory = local;
                        return _dataDirectory;
                    }
                }
                catch
                {
                }
                string fallback = Path.Combine(Path.GetTempPath(), "SlimeChiChiChi");
                TryPrepareDirectory(fallback);
                _dataDirectory = fallback;
                return _dataDirectory;
            }
        }

        private static bool TryPrepareDirectory(string directory)
        {
            try
            {
                Directory.CreateDirectory(directory);
                string probe = Path.Combine(directory, ".write-probe");
                File.WriteAllText(probe, "probe");
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string HistoryPath
        {
            get { return Path.Combine(DataDirectory, "history.tsv"); }
        }

        private static string SettingsPath
        {
            get { return Path.Combine(DataDirectory, "settings.ini"); }
        }

        private static string ShutdownStatePath
        {
            get { return Path.Combine(DataDirectory, "shutdown.deadline"); }
        }

        public static List<HistoryEntry> Load()
        {
            List<HistoryEntry> entries = new List<HistoryEntry>();
            try
            {
                if (!File.Exists(HistoryPath)) return entries;
                foreach (string line in File.ReadAllLines(HistoryPath, Encoding.UTF8))
                {
                    string[] parts = line.Split('\t');
                    if (parts.Length < 8) continue;
                    DateTime time;
                    if (!DateTime.TryParseExact(parts[0], "o", CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind, out time)) continue;
                    HistoryEntry entry = new HistoryEntry();
                    entry.Timestamp = time.ToLocalTime();
                    entry.Deep = parts[1] == "deep";
                    if (!long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out entry.AvailBefore)) continue;
                    if (!long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out entry.AvailAfter)) continue;
                    if (!long.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out entry.TrimmedBytes)) continue;
                    if (!int.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out entry.ProcessCount)) continue;
                    double seconds;
                    if (!double.TryParse(parts[6], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)) continue;
                    entry.Seconds = seconds;
                    entries.Add(entry);
                }
            }
            catch
            {
                // History is a convenience, never a reason to block optimization.
            }
            if (entries.Count > 20) entries.RemoveRange(20, entries.Count - 20);
            return entries;
        }

        public static void Save(List<HistoryEntry> entries)
        {
            lock (SyncRoot)
            {
                try
                {
                    Directory.CreateDirectory(DataDirectory);
                    StringBuilder builder = new StringBuilder();
                    int limit = Math.Min(entries.Count, 20);
                    for (int i = 0; i < limit; i++)
                    {
                        HistoryEntry entry = entries[i];
                        builder.Append(entry.Timestamp.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
                        builder.Append('\t').Append(entry.Deep ? "deep" : "trim");
                        builder.Append('\t').Append(entry.AvailBefore.ToString(CultureInfo.InvariantCulture));
                        builder.Append('\t').Append(entry.AvailAfter.ToString(CultureInfo.InvariantCulture));
                        builder.Append('\t').Append(entry.TrimmedBytes.ToString(CultureInfo.InvariantCulture));
                        builder.Append('\t').Append(entry.ProcessCount.ToString(CultureInfo.InvariantCulture));
                        builder.Append('\t').Append(entry.Seconds.ToString("0.###", CultureInfo.InvariantCulture));
                        builder.Append('\t').Append("v1");
                        builder.AppendLine();
                    }
                    File.WriteAllText(HistoryPath, builder.ToString(), new UTF8Encoding(false));
                }
                catch
                {
                    // Ignore local history write failures; the optimization result is still shown.
                }
            }
        }

        public static bool LoadDeepPreference()
        {
            string value = ReadSetting("deep");
            if (string.IsNullOrEmpty(value)) return true;
            return value != "0";
        }

        public static void SaveDeepPreference(bool enabled)
        {
            WriteSetting("deep", enabled ? "1" : "0");
        }

        public static bool LoadRememberAdmin()
        {
            return ReadSetting("remember_admin") == "1";
        }

        public static void SaveRememberAdmin(bool enabled)
        {
            WriteSetting("remember_admin", enabled ? "1" : "0");
        }

        public static string LoadAdminLaunchTarget()
        {
            return ReadSetting("admin_launch_target") ?? "";
        }

        public static void SaveAdminLaunchTarget(string path)
        {
            WriteSetting("admin_launch_target", path ?? "");
        }

        // v4: remember which page the user was on (AppPage name, e.g. "Hardware").
        public static string LoadLastPage()
        {
            return ReadSetting("last_page") ?? "";
        }

        public static void SaveLastPage(string page)
        {
            WriteSetting("last_page", page ?? "");
        }

        private static string ReadSetting(string key)
        {
            lock (SyncRoot)
            {
                try
                {
                    if (!File.Exists(SettingsPath)) return null;
                    foreach (string line in File.ReadAllLines(SettingsPath, Encoding.UTF8))
                    {
                        int equals = line.IndexOf('=');
                        if (equals <= 0) continue;
                        if (string.Equals(line.Substring(0, equals).Trim(), key, StringComparison.OrdinalIgnoreCase))
                            return line.Substring(equals + 1).Trim();
                    }
                }
                catch
                {
                }
            }
            return null;
        }

        private static void WriteSetting(string key, string value)
        {
            lock (SyncRoot)
            {
                Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    if (File.Exists(SettingsPath))
                    {
                        foreach (string line in File.ReadAllLines(SettingsPath, Encoding.UTF8))
                        {
                            int equals = line.IndexOf('=');
                            if (equals <= 0) continue;
                            values[line.Substring(0, equals).Trim()] = line.Substring(equals + 1).Trim();
                        }
                    }
                }
                catch
                {
                }
                if (string.IsNullOrEmpty(value)) values.Remove(key);
                else values[key] = value;
                try
                {
                    Directory.CreateDirectory(DataDirectory);
                    StringBuilder builder = new StringBuilder();
                    foreach (KeyValuePair<string, string> pair in values)
                    {
                        builder.Append(pair.Key).Append('=').Append(pair.Value).AppendLine();
                    }
                    File.WriteAllText(SettingsPath, builder.ToString(), new UTF8Encoding(false));
                }
                catch
                {
                }
            }
        }

        public static DateTime? LoadShutdownDeadlineUtc()
        {
            try
            {
                if (!File.Exists(ShutdownStatePath)) return null;
                string text = File.ReadAllText(ShutdownStatePath, Encoding.UTF8).Trim();
                DateTime parsed;
                if (DateTime.TryParseExact(text, "o", CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out parsed))
                {
                    return parsed.ToUniversalTime();
                }
            }
            catch
            {
            }
            return null;
        }

        public static void SaveShutdownDeadlineUtc(DateTime? deadlineUtc)
        {
            lock (SyncRoot)
            {
                try
                {
                    if (deadlineUtc.HasValue)
                    {
                        Directory.CreateDirectory(DataDirectory);
                        File.WriteAllText(ShutdownStatePath,
                            deadlineUtc.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                            new UTF8Encoding(false));
                    }
                    else if (File.Exists(ShutdownStatePath))
                    {
                        File.Delete(ShutdownStatePath);
                    }
                }
                catch
                {
                    // A stale local reminder must never block a real shutdown or cancellation.
                }
            }
        }
    }
}
