using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GUI
{
    /// One download that was still alive when the app last closed. Only the parameters are kept,
    /// not the manifest itself, so a restored session refetches the package and filters it back
    /// down to the files that were picked
    public sealed class DownloadSession
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public PackageSelection? Selection { get; set; }
        public string SavePath { get; set; } = "";
        public string DownloadUrl { get; set; } = "";
        public string SourceTitle { get; set; } = "";
        public long TotalSize { get; set; }
        public bool Paused { get; set; }
        public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
        public List<string> AssetNames { get; set; } = new();

        public bool IsUsable =>
            Selection != null && AssetNames.Count > 0 && !string.IsNullOrWhiteSpace(SavePath);
    }

    public static class DownloadSessions
    {
        private static readonly string StorePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MeiBrowser", "sessions.json");

        private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

        private static readonly object gate = new();
        private static List<DownloadSession> sessions = new();

        /// Reads what was left behind by the previous run. Safe to call more than once
        public static IReadOnlyList<DownloadSession> Load()
        {
            lock (gate)
            {
                try
                {
                    if (File.Exists(StorePath))
                    {
                        var data = JsonSerializer.Deserialize<List<DownloadSession>>(File.ReadAllText(StorePath), Json);
                        sessions = data?.Where(s => s.IsUsable).ToList() ?? new List<DownloadSession>();
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Could not read saved downloads: {ex.Message}");
                    sessions = new List<DownloadSession>();
                }

                return sessions.ToList();
            }
        }

        public static void Save(DownloadSession session)
        {
            lock (gate)
            {
                int index = sessions.FindIndex(s => s.Id == session.Id);
                if (index >= 0) sessions[index] = session;
                else sessions.Add(session);

                Flush();
            }
        }

        public static void Remove(string id)
        {
            lock (gate)
            {
                if (sessions.RemoveAll(s => s.Id == id) == 0) return;
                Flush();
            }
        }

        private static void Flush()
        {
            try
            {
                var dir = Path.GetDirectoryName(StorePath)!;
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                File.WriteAllText(StorePath, JsonSerializer.Serialize(sessions, Json));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Could not save the download list: {ex.Message}");
            }
        }
    }
}
