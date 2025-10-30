using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace MSWdownloader
{
    public class AppSettings
    {
        public string LastAppId { get; set; }
        public Dictionary<string, string> AppFolders { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string SteamCmdPath { get; set; }

        private static string GetPath() => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AppSettings.json");

        public void Save()
        {
            try
            {
                var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(GetPath(), json);
            }
            catch { }
        }

        public static AppSettings Load()
        {
            try
            {
                var path = GetPath();
                if (!File.Exists(path)) return new AppSettings();
                var json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
            catch { return new AppSettings(); }
        }
    }
}
