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
        public string HashUrl = "";
    }

    /// <summary>
    /// Mise à jour de l'appli depuis les releases GitHub (le repo doit être public).
    /// Sécurité : téléchargement uniquement depuis le dépôt attendu, vérification de l'empreinte SHA-256
    /// publiée avec la release et de l'identité de l'exe, puis remplacement sans script : l'exe en cours
    /// est renommé (Windows l'autorise) et le nouveau prend sa place dans le même dossier.
    /// </summary>
    public static class UpdateService
    {
        public static string Repo = "Raphh31/rsolve-pilotes";
        public static string AssetName = "RsolvePilotes.exe";

        public static Version Current => Assembly.GetExecutingAssembly().GetName().Version;

        static string ExpectedPrefix => "https://github.com/" + Repo + "/releases/download/";

        public static UpdateInfo Check()
        {
            try
            {
                var rel = Http.GetJson("https://api.github.com/repos/" + Repo + "/releases/latest", 10000);
                if (Json.Get(rel, "draft") is bool d && d) return null;
                if (Json.Get(rel, "prerelease") is bool pre && pre) return null;
                var tag = Json.Str(rel, "tag_name");
                var v = Versions.Parse(tag);
                if (v == null) return null;
                var assets = Json.Arr(rel, "assets");
                var asset = assets.FirstOrDefault(a => Json.Str(a, "name").Equals(AssetName, StringComparison.OrdinalIgnoreCase));
                if (asset == null) return null;
                var hash = assets.FirstOrDefault(a => Json.Str(a, "name").Equals(AssetName + ".sha256", StringComparison.OrdinalIgnoreCase));
                var cur = new Version(Current.Major, Current.Minor, Math.Max(0, Current.Build));
                var remote = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
                if (remote <= cur) return null;
                var url = Json.Str(asset, "browser_download_url");
                if (!url.StartsWith(ExpectedPrefix, StringComparison.OrdinalIgnoreCase)) return null;
                return new UpdateInfo
                {
                    Version = remote,
                    Tag = tag,
                    DownloadUrl = url,
                    HashUrl = hash == null ? "" : Json.Str(hash, "browser_download_url"),
                };
            }
            catch { return null; }
        }

        /// <summary>Télécharge et vérifie la nouvelle version, la met à la place de l'exe actuel puis la lance. L'appelant doit ensuite quitter.</summary>
        public static OperationResult Apply(UpdateInfo info)
        {
            string current, dir, download = null, old = null;
            try
            {
                current = Process.GetCurrentProcess().MainModule.FileName;
                dir = Path.GetDirectoryName(current);
                download = Path.Combine(dir, Path.GetFileNameWithoutExtension(current) + ".maj-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
                old = current + ".ancien";

                if (!info.DownloadUrl.StartsWith(ExpectedPrefix, StringComparison.OrdinalIgnoreCase))
                    return OperationResult.Fail("Adresse de téléchargement inattendue, mise à jour refusée.");

                Http.Init();
                using (var wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = "Rsolve/1.0";
                    wc.DownloadFile(info.DownloadUrl, download);

                    // Empreinte publiée par la compilation automatique : obligatoire, et le fichier doit être identique octet pour octet
                    if (string.IsNullOrEmpty(info.HashUrl))
                        return Fail(download, "Cette version n'a pas d'empreinte SHA-256 publiée : mise à jour refusée par sécurité. Télécharge-la à la main depuis GitHub.");
                    if (!info.HashUrl.StartsWith(ExpectedPrefix, StringComparison.OrdinalIgnoreCase))
                        return Fail(download, "Adresse de l'empreinte inattendue, mise à jour refusée.");
                    var expected = SignatureRules.ParseSha256(wc.DownloadString(info.HashUrl));
                    if (expected == null)
                        return Fail(download, "Empreinte publiée illisible : mise à jour annulée.");
                    if (!string.Equals(expected, Authenticode.Sha256(download), StringComparison.OrdinalIgnoreCase))
                        return Fail(download, "Le fichier téléchargé ne correspond pas à l'empreinte publiée : mise à jour annulée.");
                }

                // Le fichier doit être la même appli, dans la version annoncée
                var name = AssemblyName.GetAssemblyName(download);
                var expectedName = Assembly.GetExecutingAssembly().GetName().Name;
                if (!string.Equals(name.Name, expectedName, StringComparison.OrdinalIgnoreCase))
                    return Fail(download, "Le fichier téléchargé n'est pas " + expectedName + " : mise à jour annulée.");
                if (new Version(name.Version.Major, name.Version.Minor, Math.Max(0, name.Version.Build)) != info.Version)
                    return Fail(download, "La version téléchargée ne correspond pas à celle annoncée : mise à jour annulée.");

                // Remplacement : l'exe en cours est renommé, le nouveau prend sa place
                if (File.Exists(old)) File.Delete(old);
                File.Move(current, old);
                try
                {
                    File.Move(download, current);
                }
                catch
                {
                    File.Move(old, current);
                    throw;
                }
                Process.Start(new ProcessStartInfo(current) { UseShellExecute = true, WorkingDirectory = dir });
                return OperationResult.Success("Mise à jour installée, redémarrage de l'appli");
            }
            catch (Exception ex)
            {
                return Fail(download, "Mise à jour impossible : " + ex.Message);
            }
        }

        static OperationResult Fail(string download, string message)
        {
            try { if (download != null && File.Exists(download)) File.Delete(download); } catch { }
            return OperationResult.Fail(message);
        }

        /// <summary>Au lancement : supprime l'ancienne version laissée par une mise à jour.</summary>
        public static void CleanupAfterUpdate()
        {
            try
            {
                var current = Process.GetCurrentProcess().MainModule.FileName;
                var old = current + ".ancien";
                for (int i = 0; i < 10 && File.Exists(old); i++)
                {
                    try { File.Delete(old); }
                    catch { System.Threading.Thread.Sleep(300); } // l'ancienne instance finit de se fermer
                }
                foreach (var tmp in Directory.GetFiles(Path.GetDirectoryName(current), Path.GetFileNameWithoutExtension(current) + ".maj-*.tmp"))
                    try { File.Delete(tmp); } catch { }
            }
            catch { }
        }
    }
}
