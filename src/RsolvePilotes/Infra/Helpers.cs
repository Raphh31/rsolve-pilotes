using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace RsolvePilotes.Infra
{
    /// <summary>Base pour les objets affichés qui changent pendant l'exécution.</summary>
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(name);
            return true;
        }

        protected void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>Accès simple à WMI.</summary>
    public static class Wmi
    {
        public static List<ManagementBaseObject> Query(string query, string scope = @"root\cimv2")
        {
            using (var searcher = new ManagementObjectSearcher(scope, query))
            {
                return searcher.Get().Cast<ManagementBaseObject>().ToList();
            }
        }

        public static string Str(ManagementBaseObject o, string prop)
        {
            try { return o[prop]?.ToString()?.Trim() ?? ""; }
            catch { return ""; }
        }

        public static object Raw(ManagementBaseObject o, string prop)
        {
            try { return o[prop]; }
            catch { return null; }
        }

        /// <summary>Convertit une date WMI (20230115000000.******+***) en DateTime.</summary>
        public static DateTime? Date(string wmi)
        {
            if (string.IsNullOrEmpty(wmi) || wmi.Length < 8) return null;
            if (DateTime.TryParseExact(wmi.Substring(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var d))
                return d;
            return null;
        }
    }

    /// <summary>Requêtes HTTP compatibles Windows 7 (TLS 1.2 forcé).</summary>
    public static class Http
    {
        static Http()
        {
            // 3072 = TLS 1.2 ; nécessaire sur Windows 7/8 où il n'est pas activé par défaut
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
        }

        public static void Init() { }

        public static string Get(string url, int timeoutMs = 20000)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "RsolvePilotes/1.0 (+https://github.com/Raphh31)";
            req.Accept = "application/json, text/plain, */*";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            using (var resp = req.GetResponse())
            using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        public static object GetJson(string url, int timeoutMs = 20000)
        {
            var json = Get(url, timeoutMs);
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            return serializer.DeserializeObject(json);
        }
    }

    /// <summary>Petites aides pour lire du JSON désérialisé.</summary>
    public static class Json
    {
        public static object Get(object node, string key)
            => node is Dictionary<string, object> d && d.TryGetValue(key, out var v) ? v : null;

        public static string Str(object node, string key) => Get(node, key)?.ToString() ?? "";

        public static object[] Arr(object node, string key) => Get(node, key) as object[] ?? new object[0];
    }

    public static class Versions
    {
        /// <summary>Extrait un numéro de version (1.2, 1.2.3 ou 1.2.3.4) d'un texte.</summary>
        public static Version Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var m = Regex.Match(text, @"\d+(\.\d+){1,3}");
            return m.Success && Version.TryParse(m.Value, out var v) ? v : null;
        }

        /// <summary>Retourne la dernière version trouvée en fin de texte (titres Windows Update).</summary>
        public static string LastIn(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var matches = Regex.Matches(text, @"\d+\.\d+\.\d+\.\d+");
            return matches.Count > 0 ? matches[matches.Count - 1].Value : "";
        }
    }

    public static class Hw
    {
        /// <summary>Identifiant matériel court : VEN_xxxx&amp;DEV_xxxx (PCI, audio) ou VID_xxxx&amp;PID_xxxx (USB).</summary>
        public static string Key(string hwid)
        {
            if (string.IsNullOrEmpty(hwid)) return null;
            var m = Regex.Match(hwid, @"(VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4}|VID_[0-9A-F]{4}&PID_[0-9A-F]{4})", RegexOptions.IgnoreCase);
            return m.Success ? m.Value.ToUpperInvariant() : null;
        }
    }

    public static class Format
    {
        public static string Size(long bytes)
        {
            if (bytes <= 0) return "";
            string[] units = { "o", "Ko", "Mo", "Go", "To" };
            double v = bytes;
            int i = 0;
            while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
            return v.ToString(i == 0 ? "0" : "0.#", CultureInfo.GetCultureInfo("fr-FR")) + " " + units[i];
        }

        public static string Date(DateTime? d) => d.HasValue ? d.Value.ToString("dd/MM/yyyy") : "";

        public static string Age(DateTime? d)
        {
            if (!d.HasValue) return "";
            var days = (DateTime.Now - d.Value).TotalDays;
            if (days < 0) return "";
            if (days < 60) return "récent";
            if (days < 365) return ((int)(days / 30)) + " mois";
            var years = (int)(days / 365);
            return years + (years > 1 ? " ans" : " an");
        }
    }

    public static class OsInfo
    {
        public static Version Version => Environment.OSVersion.Version;

        public static int Build => Environment.OSVersion.Version.Build;

        public static bool IsWin10OrLater => Version.Major >= 10;

        /// <summary>pnputil /export-driver et /add-driver existent depuis Windows 10 1607.</summary>
        public static bool HasModernPnputil => IsWin10OrLater && Build >= 14393;

        public static bool IsWin81OrLater => Version.Major > 6 || (Version.Major == 6 && Version.Minor >= 3);

        public static string SystemTool(string exe)
        {
            var sys = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            // Processus 32 bits sur Windows 64 bits : System32 est redirigé, on passe par Sysnative
            if (!Environment.Is64BitProcess && Environment.Is64BitOperatingSystem)
            {
                var sysnative = Path.Combine(sys, "Sysnative", exe);
                if (File.Exists(sysnative)) return sysnative;
            }
            return Path.Combine(sys, "System32", exe);
        }
    }

    public class ProcessResult
    {
        public int ExitCode;
        public string Output = "";
        public bool TimedOut;
    }

    public static class Proc
    {
        /// <summary>Lance un outil système sans fenêtre et récupère sa sortie.</summary>
        public static ProcessResult Run(string file, string args, int timeoutMs = 600000)
        {
            var psi = new ProcessStartInfo(file, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
                StandardErrorEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
            };
            var sb = new StringBuilder();
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                var finished = p.WaitForExit(timeoutMs);
                if (!finished)
                {
                    try { p.Kill(); } catch { }
                    return new ProcessResult { ExitCode = -1, Output = sb.ToString(), TimedOut = true };
                }
                p.WaitForExit();
                return new ProcessResult { ExitCode = p.ExitCode, Output = sb.ToString() };
            }
        }

        /// <summary>Page web, fichier ou dossier : ouvert sans les droits administrateur de l'appli.</summary>
        public static void OpenAsUser(string target)
        {
            if (!DesktopShell.Open(target, null)) Open(target);
        }

        /// <summary>Outil Windows lancé avec les droits de l'appli (administrateur).</summary>
        public static void Open(string target, string args = null)
        {
            try
            {
                var psi = new ProcessStartInfo(target) { UseShellExecute = true };
                if (!string.IsNullOrEmpty(args)) psi.Arguments = args;
                Process.Start(psi);
            }
            catch { }
        }
    }

    /// <summary>Dossiers de l'appli : à côté de l'exe (clé USB) si possible, sinon dans le profil.</summary>
    public static class AppPaths
    {
        public static string AppDir => AppDomain.CurrentDomain.BaseDirectory;

        /// <summary>Emplacement choisi par l'appli qui utilise ce moteur (la Boîte à outils range tout sur la clé dans WinPE).</summary>
        public static Func<string, string> DataDirOverride;

        public static string DataDir(string name)
        {
            if (DataDirOverride != null) return DataDirOverride(name);
            var local = Path.Combine(AppDir, name);
            if (TryEnsureWritable(local)) return local;
            var fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rsolve", "Pilotes", name);
            Directory.CreateDirectory(fallback);
            return fallback;
        }

        static bool TryEnsureWritable(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                var probe = Path.Combine(dir, ".rsolve-test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        public static string SafeFileName(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Replace(' ', '_');
        }
    }

    /// <summary>Réglages persistants (mode Manuel/Auto, filtres).</summary>
    public static class Settings
    {
        static string FilePath => Path.Combine(AppPaths.DataDir("Config"), "reglages.txt");

        public static Dictionary<string, string> Load()
        {
            var d = new Dictionary<string, string>();
            try
            {
                if (!File.Exists(FilePath)) return d;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var i = line.IndexOf('=');
                    if (i > 0) d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                }
            }
            catch { }
            return d;
        }

        public static void Save(Dictionary<string, string> values)
        {
            try { File.WriteAllLines(FilePath, values.Select(kv => kv.Key + "=" + kv.Value)); }
            catch { }
        }
    }
}
