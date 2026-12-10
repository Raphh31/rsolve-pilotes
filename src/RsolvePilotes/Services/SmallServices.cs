using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using RsolvePilotes.Infra;
using RsolvePilotes.Models;

namespace RsolvePilotes.Services
{
    /// <summary>Périphériques présents sans pilote ou en erreur (point d'exclamation jaune).</summary>
    public static class MissingDeviceService
    {
        // 22 = désactivé volontairement, 45 = débranché : on ne les signale pas
        static readonly int[] Ignored = { 0, 22, 45 };

        public static List<MissingDevice> GetMissing()
        {
            var list = new List<MissingDevice>();
            foreach (var d in Wmi.Query("SELECT Name, DeviceID, PNPClass, HardwareID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0"))
            {
                int code;
                int.TryParse(Wmi.Str(d, "ConfigManagerErrorCode"), out code);
                if (Ignored.Contains(code)) continue;
                var ids = Wmi.Raw(d, "HardwareID") as string[] ?? new string[0];
                var name = Wmi.Str(d, "Name");
                list.Add(new MissingDevice
                {
                    Name = string.IsNullOrEmpty(name) ? "Périphérique inconnu" : name,
                    DeviceId = Wmi.Str(d, "DeviceID"),
                    ClassName = Wmi.Str(d, "PNPClass"),
                    HardwareIds = ids,
                    ErrorCode = code,
                });
            }
            return list;
        }
    }

    /// <summary>Pilotes ou matériels que l'utilisateur ne veut plus voir proposés.</summary>
    public static class IgnoreService
    {
        static string FilePath => Path.Combine(AppPaths.DataDir("Config"), "ignores.txt");

        static HashSet<string> Load()
        {
            try
            {
                return File.Exists(FilePath)
                    ? new HashSet<string>(File.ReadAllLines(FilePath).Where(l => l.Trim().Length > 0), StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
            catch { return new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
        }

        static void Save(HashSet<string> set)
        {
            try { File.WriteAllLines(FilePath, set.OrderBy(s => s)); } catch { }
        }

        public static Func<DriverUpdateItem, bool> Matcher()
        {
            var set = Load();
            return u => set.Contains("M|" + u.IgnoreKey) || set.Contains("V|" + u.IgnoreKey + "|" + u.NewVersion);
        }

        /// <summary>Ignore tout ce matériel (toutes versions) ou seulement cette version.</summary>
        public static void Add(DriverUpdateItem u, bool wholeDevice)
        {
            var set = Load();
            set.Add(wholeDevice ? "M|" + u.IgnoreKey : "V|" + u.IgnoreKey + "|" + u.NewVersion);
            Save(set);
        }

        public static int Count => Load().Count;

        public static void Clear()
        {
            try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { }
        }
    }

    /// <summary>Historique des installations, gardé avec l'appli (pratique sur une clé USB).</summary>
    public static class HistoryService
    {
        public static string FilePath => Path.Combine(AppPaths.DataDir("Config"), "historique.csv");

        public static void Append(HistoryEntry e)
        {
            try
            {
                var isNew = !File.Exists(FilePath);
                var sb = new StringBuilder();
                if (isNew) sb.AppendLine("Date;PC;Périphérique;Ancienne version;Nouvelle version;Source;Résultat;OK");
                sb.AppendLine(string.Join(";", new[]
                {
                    e.Date.ToString("yyyy-MM-dd HH:mm:ss"), e.Computer, e.Device, e.OldVersion, e.NewVersion, e.Source, e.Result, e.Success ? "1" : "0"
                }.Select(Clean)));
                File.AppendAllText(FilePath, sb.ToString(), new UTF8Encoding(true));
            }
            catch { }
        }

        public static List<HistoryEntry> Load()
        {
            var list = new List<HistoryEntry>();
            try
            {
                if (!File.Exists(FilePath)) return list;
                foreach (var line in File.ReadAllLines(FilePath).Skip(1))
                {
                    var p = line.Split(';');
                    if (p.Length < 8) continue;
                    DateTime.TryParse(p[0], out var date);
                    list.Add(new HistoryEntry
                    {
                        Date = date, Computer = p[1], Device = p[2], OldVersion = p[3], NewVersion = p[4],
                        Source = p[5], Result = p[6], Success = p[7] == "1",
                    });
                }
            }
            catch { }
            return list.OrderByDescending(h => h.Date).ToList();
        }

        static string Clean(string s) => (s ?? "").Replace(";", ",").Replace("\r", " ").Replace("\n", " ");
    }

    public class UpdateInfo
    {
        public Version Version;
        public string Tag = "";
        public string DownloadUrl = "";
    }

    /// <summary>Mise à jour de l'appli depuis les releases GitHub (le repo doit être public).</summary>
    public static class UpdateService
    {
        public const string Repo = "Raphh31/rsolve-pilotes";

        public static Version Current => Assembly.GetExecutingAssembly().GetName().Version;

        public static UpdateInfo Check()
        {
            try
            {
                var rel = Http.GetJson("https://api.github.com/repos/" + Repo + "/releases/latest", 10000);
                var tag = Json.Str(rel, "tag_name");
                var v = Versions.Parse(tag);
                if (v == null) return null;
                var asset = Json.Arr(rel, "assets").FirstOrDefault(a => Json.Str(a, "name").Equals("RsolvePilotes.exe", StringComparison.OrdinalIgnoreCase));
                if (asset == null) return null;
                var cur = new Version(Current.Major, Current.Minor, Math.Max(0, Current.Build));
                var remote = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
                if (remote <= cur) return null;
                return new UpdateInfo { Version = remote, Tag = tag, DownloadUrl = Json.Str(asset, "browser_download_url") };
            }
            catch { return null; }
        }

        /// <summary>Télécharge la nouvelle version, la met à la place de l'exe actuel et relance.</summary>
        public static OperationResult Apply(UpdateInfo info)
        {
            try
            {
                var current = Process.GetCurrentProcess().MainModule.FileName;
                var newExe = Path.Combine(Path.GetTempPath(), "RsolvePilotes_nouveau.exe");
                using (var wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = "RsolvePilotes/1.0";
                    wc.DownloadFile(info.DownloadUrl, newExe);
                }
                if (new FileInfo(newExe).Length < 50000) return OperationResult.Fail("Fichier téléchargé invalide");

                var pid = Process.GetCurrentProcess().Id;
                var script = Path.Combine(Path.GetTempPath(), "RsolvePilotes_maj.cmd");
                File.WriteAllText(script,
                    "@echo off\r\n" +
                    ":attente\r\n" +
                    "tasklist /fi \"PID eq " + pid + "\" | find \"" + pid + "\" >nul && (timeout /t 1 /nobreak >nul & goto attente)\r\n" +
                    "move /y \"" + newExe + "\" \"" + current + "\" >nul\r\n" +
                    "start \"\" \"" + current + "\"\r\n" +
                    "del \"%~f0\"\r\n", Encoding.Default);

                Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + script + "\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                });
                return OperationResult.Success("Mise à jour prête, redémarrage de l'appli");
            }
            catch (Exception ex)
            {
                return OperationResult.Fail("Mise à jour impossible : " + ex.Message);
            }
        }
    }
}
