using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using RsolvePilotes.Infra;
using RsolvePilotes.Models;

namespace RsolvePilotes.Services
{
    /// <summary>
    /// Catalogue Microsoft Update (catalog.update.microsoft.com) : base officielle de tous les pilotes
    /// certifiés publiés par les fabricants, souvent plus à jour que ce que Windows Update propose seul.
    /// </summary>
    public static class CatalogService
    {
        const string SearchUrl = "https://www.catalog.update.microsoft.com/Search.aspx?q=";
        const string DownloadDialogUrl = "https://www.catalog.update.microsoft.com/DownloadDialog.aspx";

        // Classes de périphériques interrogées même avec un pilote Windows d'origine
        // (pas le son ni le stockage : DeviceRules.CatalogSkips)
        static readonly HashSet<string> AlwaysCheck = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "NET", "BLUETOOTH", "IMAGE", "CAMERA", "BIOMETRIC" };

        // Classes jamais interrogées (GPU géré à part, le reste n'a pas de pilote fabricant)
        static readonly HashSet<string> NeverCheck = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "DISPLAY", "MONITOR", "VOLUME", "VOLUMESNAPSHOT", "SOFTWAREDEVICE", "SOFTWARECOMPONENT", "PROCESSOR",
          "PRINTER", "PRINTQUEUE", "DISKDRIVE", "AUDIOENDPOINT", "KEYBOARD", "MOUSE", "LEGACYDRIVER", "COMPUTER" };

        class CatalogRow
        {
            public string Id = "";
            public string Title = "";
            public string Products = "";
            public string Classification = "";
            public DateTime? Updated;
            public string Version = "";
            public long Size;
        }

        /// <summary>Cherche dans le catalogue une version plus récente pour chaque périphérique.</summary>
        public static List<DriverUpdateItem> Search(List<InstalledDriver> installed, Action<string> log)
        {
            ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 8);

            // Un appel par identifiant matériel (VEN_xxxx&DEV_xxxx ou VID_xxxx&PID_xxxx)
            var targets = new Dictionary<string, InstalledDriver>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in installed)
            {
                if (NeverCheck.Contains(d.RawClass)) continue;
                // Matériel qui marche : jamais de pilote du Catalogue pour le son, le stockage, le chipset, le BIOS
                if (DeviceRules.CatalogSkips(d.RawClass, new[] { d.HardwareId }, d.DeviceName)) continue;
                if (d.IsInbox && !AlwaysCheck.Contains(d.RawClass)) continue;
                var key = HardwareKey(d.HardwareId);
                if (key == null || targets.ContainsKey(key)) continue;
                targets[key] = d;
            }
            log?.Invoke("Catalogue Microsoft : " + targets.Count + " périphérique(s) à vérifier");

            var results = new List<DriverUpdateItem>();
            var gate = new SemaphoreSlim(4);
            var tasks = targets.Select(async kv =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    var item = await Task.Run(() => CheckOne(kv.Key, kv.Value)).ConfigureAwait(false);
                    if (item != null) lock (results) results.Add(item);
                }
                catch (Exception ex)
                {
                    log?.Invoke("Catalogue " + kv.Value.DeviceName + " : " + ex.Message);
                }
                finally { gate.Release(); }
            }).ToArray();
            Task.WaitAll(tasks);
            return results;
        }

        public static string HardwareKey(string hwid) => Hw.Key(hwid);

        /// <summary>Pilotes du catalogue compatibles avec ce Windows, du plus récent au plus ancien.</summary>
        static List<CatalogRow> FetchRows(string key)
        {
            var html = Http.Get(SearchUrl + Uri.EscapeDataString(key), 30000);
            var parsed = ParseRows(html);
            if (parsed.Count == 0 && html.IndexOf("goToDetails", StringComparison.OrdinalIgnoreCase) >= 0)
                throw new Exception("format de page du catalogue inattendu");
            return parsed
                .Where(r => r.Classification.StartsWith("Drivers", StringComparison.OrdinalIgnoreCase))
                .Where(r => IsCompatible(r))
                .OrderByDescending(r => r.Updated ?? DateTime.MinValue)
                .ThenByDescending(r => Versions.Parse(r.Version) ?? new Version(0, 0))
                .ToList();
        }

        /// <summary>Toutes les versions disponibles pour un périphérique (une ligne par version).</summary>
        public static List<CatalogVersion> ListVersions(string hardwareId)
        {
            var key = Hw.Key(hardwareId);
            if (key == null) return new List<CatalogVersion>();
            return FetchRows(key)
                .GroupBy(r => r.Version)
                .Select(g => g.First())
                .Select(r => new CatalogVersion { Id = r.Id, Title = r.Title, Version = r.Version, Date = r.Updated, SizeBytes = r.Size })
                .ToList();
        }

        /// <summary>Cherche un pilote pour un périphérique qui n'en a pas.</summary>
        public static DriverUpdateItem FindForMissing(MissingDevice dev)
        {
            foreach (var key in dev.HardwareIds.Select(Hw.Key).Where(k => k != null).Distinct())
            {
                var rows = FetchRows(key);
                if (rows.Count == 0) continue;
                var best = rows[0];
                return new DriverUpdateItem
                {
                    CatalogId = best.Id,
                    Title = best.Title,
                    Model = dev.Name,
                    DriverClass = dev.ClassName,
                    Provider = ProviderFromTitle(best.Title, ""),
                    HardwareId = dev.HardwareIds.FirstOrDefault(h => Hw.Key(h) == key) ?? key,
                    NewVersion = best.Version,
                    Date = best.Updated,
                    SizeBytes = best.Size,
                    IsMissingDriver = true,
                    IsSelected = true,
                    Status = dev.ErrorText,
                    DeviceId = dev.DeviceId,
                    IsSensitive = DeviceRules.IsAudio(dev.ClassName, dev.HardwareIds, dev.Name),
                };
            }
            return null;
        }

        static DriverUpdateItem CheckOne(string key, InstalledDriver dev)
        {
            var rows = FetchRows(key);
            if (rows.Count == 0) return null;

            // La plus récente d'abord (date de publication), puis le numéro de version
            var best = rows[0];

            var vNew = Versions.Parse(best.Version);
            var vOld = Versions.Parse(dev.Version);
            if (vNew == null || vOld == null) return null;

            bool newer = vNew > vOld;
            bool schemeMismatch = false;
            if (!newer)
            {
                // Numérotation différente (ex. 25.40.x installé, 1.1147.x proposé) : on se fie à la date
                bool otherScheme = vNew.Major != vOld.Major;
                if (otherScheme && best.Updated.HasValue && dev.Date.HasValue
                    && best.Updated.Value > dev.Date.Value.AddDays(60))
                    schemeMismatch = true;
                else
                    return null;
            }

            var item = new DriverUpdateItem
            {
                CatalogId = best.Id,
                Title = best.Title,
                Model = dev.DeviceName,
                DriverClass = dev.DeviceClass,
                Provider = ProviderFromTitle(best.Title, dev.Provider),
                HardwareId = dev.HardwareId,
                NewVersion = best.Version,
                InstalledVersion = dev.Version,
                InstalledInf = dev.InfName,
                Date = best.Updated,
                SizeBytes = best.Size,
                IsSchemeMismatch = schemeMismatch,
                DeviceId = dev.DeviceId,
                IsSensitive = DeviceRules.IsAudio(dev.RawClass, new[] { dev.HardwareId }, dev.DeviceName),
            };
            if (item.IsSensitive)
            {
                // Pilote son : celui du fabricant du PC (Windows Update) reste le plus sûr
                item.IsSelected = false;
                item.Status = "Pilote son : celui du fabricant du PC est le plus sûr, à n'installer que si le son pose problème";
            }
            else if (schemeMismatch)
            {
                item.IsSelected = false;
                item.Status = "Numérotation différente : plus récent d'après la date, à toi de voir";
            }
            else
            {
                item.IsSelected = true;
            }
            return item;
        }

        static string ProviderFromTitle(string title, string fallback)
        {
            // "Realtek Net Driver Update (1125.33.50.909)" ou "MEDIATEK Inc. - Net - 3.6.0.1427"
            var dash = title.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0) return title.Substring(0, dash).Trim();
            return string.IsNullOrEmpty(fallback) ? "" : fallback;
        }

        // ---------- Lecture de la page de résultats ----------

        static List<CatalogRow> ParseRows(string html)
        {
            var list = new List<CatalogRow>();
            var rowRx = new Regex(@"<tr[^>]*\bid=""([0-9a-fA-F\-]{36})_R\d+""[^>]*>(.*?)</tr>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);
            var cellRx = new Regex(@"<td[^>]*>(.*?)</td>", RegexOptions.Singleline | RegexOptions.IgnoreCase);

            foreach (Match row in rowRx.Matches(html))
            {
                var cells = cellRx.Matches(row.Groups[2].Value).Cast<Match>().Select(c => c.Groups[1].Value).ToList();
                if (cells.Count < 7) continue;
                var r = new CatalogRow
                {
                    Id = row.Groups[1].Value,
                    Title = Clean(cells[1]),
                    Products = Clean(cells[2]),
                    Classification = Clean(cells[3]),
                    Version = Clean(cells[5]),
                };
                if (DateTime.TryParse(Clean(cells[4]), CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out var d))
                    r.Updated = d;
                // Taille exacte en octets dans un span caché (…_originalSize)
                var orig = Regex.Match(cells[6], @"originalSize[^>]*>\s*(\d+)\s*<", RegexOptions.IgnoreCase);
                if (orig.Success) long.TryParse(orig.Groups[1].Value, out r.Size);
                list.Add(r);
            }
            return list;
        }

        static string Clean(string cellHtml)
        {
            var noTags = Regex.Replace(cellHtml, "<[^>]+>", " ");
            return Regex.Replace(WebUtility.HtmlDecode(noTags), @"\s+", " ").Trim();
        }

        // ---------- Compatibilité avec le Windows du PC ----------

        static bool IsCompatible(CatalogRow r)
        {
            var arm = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE")?.IndexOf("ARM", StringComparison.OrdinalIgnoreCase) >= 0;
            var text = r.Title + " " + r.Products;
            if (!arm && text.IndexOf("ARM64", StringComparison.OrdinalIgnoreCase) >= 0) return false;

            var v = OsInfo.Version;
            if (v.Major >= 10 && OsInfo.Build >= 22000)
            {
                // Windows 11 : "Windows 11 Client, version 24H2 and later" ou "Windows 10, version 1903 and later"
                var current = CurrentFeatureVersion();
                foreach (Match m in Regex.Matches(r.Products, @"Windows 11[^,]*?, version (\d{2})H(\d)", RegexOptions.IgnoreCase))
                {
                    var needed = int.Parse(m.Groups[1].Value) * 10 + int.Parse(m.Groups[2].Value);
                    if (current == 0 || needed <= current) return true;
                }
                if (Regex.IsMatch(r.Products, @"Windows 11", RegexOptions.IgnoreCase)
                    && !Regex.IsMatch(r.Products, @"Windows 11[^,]*?, version", RegexOptions.IgnoreCase)) return true;
                return Regex.IsMatch(r.Products, @"Windows 10[^,]*and later", RegexOptions.IgnoreCase);
            }
            if (v.Major >= 10) return r.Products.IndexOf("Windows 10", StringComparison.OrdinalIgnoreCase) >= 0;
            if (v.Major == 6 && v.Minor == 3) return r.Products.IndexOf("Windows 8.1", StringComparison.OrdinalIgnoreCase) >= 0;
            if (v.Major == 6 && v.Minor == 2) return Regex.IsMatch(r.Products, @"Windows 8(?!\.1)", RegexOptions.IgnoreCase);
            if (v.Major == 6 && v.Minor == 1) return r.Products.IndexOf("Windows 7", StringComparison.OrdinalIgnoreCase) >= 0;
            return false;
        }

        /// <summary>Version de Windows 11 sous forme 252 pour 25H2, 0 si inconnue.</summary>
        static int CurrentFeatureVersion()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    var dv = k?.GetValue("DisplayVersion") as string ?? "";
                    var m = Regex.Match(dv, @"(\d{2})H(\d)", RegexOptions.IgnoreCase);
                    if (m.Success) return int.Parse(m.Groups[1].Value) * 10 + int.Parse(m.Groups[2].Value);
                }
            }
            catch { }
            return 0;
        }

        // ---------- Téléchargement et installation ----------

        /// <summary>
        /// Télécharge le .cab du catalogue et l'extrait. Retourne le dossier des .inf.
        /// Sécurité : dossier de travail protégé (personne ne peut échanger les fichiers avant l'installation),
        /// HTTPS en priorité, et l'archive doit porter une signature Microsoft valide si elle arrive en HTTP.
        /// </summary>
        static string DownloadAndExtract(string catalogId, string work, Action<string> onStatus)
        {
            onStatus("Recherche du fichier…");
            var url = GetDownloadUrl(catalogId);
            if (string.IsNullOrEmpty(url)) throw new Exception("lien de téléchargement introuvable dans le catalogue");
            if (!IsMicrosoftHost(url)) throw new Exception("lien de téléchargement inattendu (" + new Uri(url).Host + ")");

            var extract = Path.Combine(work, "pilote");
            Directory.CreateDirectory(extract);
            var cab = Path.Combine(work, "pilote.cab");

            onStatus("Téléchargement…");
            var secure = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "RsolvePilotes/1.0";
                if (!secure)
                {
                    // Les serveurs de Windows Update répondent aussi en HTTPS : on essaie d'abord
                    try { wc.DownloadFile("https://" + url.Substring("http://".Length), cab); secure = true; }
                    catch { }
                }
                if (!secure) wc.DownloadFile(url, cab);
            }

            using (new FileStream(cab, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var signedByMicrosoft = Authenticode.IsSignedBy(cab, "Microsoft");
                if (!secure && !signedByMicrosoft)
                    throw new Exception("archive reçue sans HTTPS et sans signature Microsoft valide : installation refusée");
                onStatus("Extraction…");
                var ex = Proc.Run(OsInfo.SystemTool("expand.exe"), "\"" + cab + "\" -F:* \"" + extract + "\"", 300000);
                if (Directory.GetFiles(extract, "*.inf", SearchOption.AllDirectories).Length == 0)
                    throw new Exception("archive vide ou illisible (code " + ex.ExitCode + ")");
            }
            return extract;
        }

        static bool IsMicrosoftHost(string url)
        {
            try
            {
                var u = new Uri(url);
                if (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) return false;
                var h = u.Host.ToLowerInvariant();
                return h == "windowsupdate.com" || h.EndsWith(".windowsupdate.com") || h == "microsoft.com" || h.EndsWith(".microsoft.com");
            }
            catch { return false; }
        }

        static InstallOutcome AddDriver(string folder, bool install)
        {
            var pnputil = OsInfo.SystemTool("pnputil.exe");
            if (OsInfo.HasModernPnputil)
            {
                var r = Proc.Run(pnputil, "/add-driver \"" + Path.Combine(folder, "*.inf") + "\" /subdirs" + (install ? " /install" : ""), 900000);
                switch (r.ExitCode)
                {
                    case 0: return new InstallOutcome { Success = true, Message = "Installé" };
                    case 3010: return new InstallOutcome { Success = true, RebootRequired = true, Message = "Installé (redémarrage requis)" };
                    case 259: return new InstallOutcome { Message = "Pilote ajouté mais Windows a gardé l'actuel (pas meilleur pour ce matériel)" };
                    default: return new InstallOutcome { Message = "Échec de l'installation (pnputil code " + r.ExitCode + ")" };
                }
            }

            int ok = 0;
            foreach (var inf in Directory.GetFiles(folder, "*.inf", SearchOption.AllDirectories))
                if (Proc.Run(pnputil, "-i -a \"" + inf + "\"", 600000).ExitCode == 0) ok++;
            return ok > 0
                ? new InstallOutcome { Success = true, Message = "Installé" }
                : new InstallOutcome { Message = "Échec de l'installation" };
        }

        /// <summary>Tous les identifiants matériels d'un périphérique (le plus précis d'abord), ou null s'il est introuvable.</summary>
        static string[] DeviceIds(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return null;
            try
            {
                var o = Wmi.Query("SELECT HardwareID, CompatibleID FROM Win32_PnPEntity WHERE DeviceID='" + deviceId.Replace("\\", "\\\\").Replace("'", "\\'") + "'").FirstOrDefault();
                if (o == null) return null;
                var hw = Wmi.Raw(o, "HardwareID") as string[] ?? new string[0];
                return hw.Length > 0 ? hw : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// Le paquet téléchargé prend-il vraiment en charge CE périphérique ? Le Catalogue est interrogé avec
        /// VEN/DEV seulement : il renvoie aussi des paquets faits pour d'autres modèles de PC. Pour le son, le paquet
        /// doit citer le modèle exact (SUBSYS), sinon il pourrait remplacer le pilote du fabricant et couper le son.
        /// Retourne null si c'est bon, sinon la raison du refus.
        /// </summary>
        static string CheckFits(string folder, string deviceId, string hardwareId, bool sensitive)
        {
            var ids = DeviceIds(deviceId) ?? (string.IsNullOrEmpty(hardwareId) ? null : new[] { hardwareId });
            if (ids == null) return null;
            var declared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var inf in Directory.GetFiles(folder, "*.inf", SearchOption.AllDirectories))
            {
                try { declared.UnionWith(DeviceRules.InfIds(File.ReadAllText(inf))); } catch { }
            }
            if (DeviceRules.InfMatch(declared, ids, sensitive) != null) return null;
            return sensitive && DeviceRules.InfMatch(declared, ids, false) != null
                ? "pilote son prévu pour d'autres modèles de PC (il pourrait couper le son), installation annulée"
                : "ce paquet ne prend pas en charge ce périphérique précis, installation annulée";
        }

        public static InstallOutcome Install(DriverUpdateItem item, Action<string> onStatus)
        {
            var work = SecureTemp.NewDirectory("rsolve-pilote");
            try
            {
                var folder = DownloadAndExtract(item.CatalogId, work, onStatus);
                var refused = CheckFits(folder, item.DeviceId, item.HardwareId, item.IsSensitive);
                if (refused != null) return new InstallOutcome { Message = "Pas installé : " + refused };
                onStatus("Installation…");
                return AddDriver(folder, true);
            }
            catch (Exception e)
            {
                return new InstallOutcome { Message = "Erreur : " + e.Message };
            }
            finally
            {
                SecureTemp.Delete(work);
            }
        }

        /// <summary>
        /// Installe une version précise (souvent plus ancienne). Windows choisit toujours le pilote le plus
        /// récent du magasin : on retire donc le paquet actuel (sauvegardé avant) puis on installe celui demandé.
        /// </summary>
        public static InstallOutcome InstallSpecificVersion(InstalledDriver current, CatalogVersion target, Action<string> onStatus)
        {
            if (!OsInfo.HasModernPnputil)
                return new InstallOutcome { Message = "Retour à une version précise disponible à partir de Windows 10" };

            var work = SecureTemp.NewDirectory("rsolve-pilote");
            try
            {
                var folder = DownloadAndExtract(target.Id, work, onStatus);
                var refused = CheckFits(folder, current.DeviceId, current.HardwareId, DeviceRules.IsAudio(current.RawClass, new[] { current.HardwareId }, current.DeviceName));
                if (refused != null) return new InstallOutcome { Message = "Pas installé : " + refused };

                string backupDir = null;
                var before = DriverGuard.Take(current.DeviceId);
                if (current.IsOemPackage)
                {
                    // Nom du paquet vérifié avant de le passer à pnputil (oemNN.inf uniquement)
                    if (!System.Text.RegularExpressions.Regex.IsMatch(current.InfName ?? "", @"^oem\d+\.inf$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                        return new InstallOutcome { Message = "Nom de pilote inattendu (" + current.InfName + "), retour annulé" };

                    onStatus("Sauvegarde du pilote actuel…");
                    var bk = BackupService.ExportInfs(new[] { current.InfName }, "avant-retour");
                    if (!bk.Ok) return new InstallOutcome { Message = "Sauvegarde du pilote actuel impossible, retour annulé" };
                    backupDir = bk.Path;

                    onStatus("Retrait du pilote actuel…");
                    var del = Proc.Run(OsInfo.SystemTool("pnputil.exe"), "/delete-driver " + current.InfName + " /uninstall /force", 600000);
                    if (del.ExitCode != 0 && del.ExitCode != 3010)
                        return new InstallOutcome { Message = "Impossible de retirer le pilote actuel (code " + del.ExitCode + ")" };
                }

                onStatus("Installation de la version " + target.Version + "…");
                var r = AddDriver(folder, true);
                if (!r.Success && !string.IsNullOrEmpty(backupDir) && Directory.Exists(backupDir))
                {
                    // Échec : on remet le pilote d'avant pour ne pas laisser le périphérique sans pilote
                    onStatus("Échec, remise du pilote précédent…");
                    var back = AddDriver(backupDir, true);
                    r.Message += back.Success ? " · pilote précédent remis" : " · ATTENTION : remets le pilote depuis la sauvegarde " + backupDir;
                }
                Proc.Run(OsInfo.SystemTool("pnputil.exe"), "/scan-devices", 120000);
                if (r.Success)
                {
                    r.Message = "Version " + target.Version + " installée" + (r.RebootRequired ? " (redémarrage requis)" : "");
                    // Le paquet d'avant a été retiré : s'il faut revenir en arrière, on repart de sa sauvegarde
                    var problem = DriverGuard.Verify(before, r.RebootRequired, onStatus, () =>
                    {
                        if (string.IsNullOrEmpty(backupDir) || !Directory.Exists(backupDir)) return "pas de sauvegarde du pilote d'avant.";
                        var back = AddDriver(backupDir, true);
                        return back.Success ? null : "sauvegarde " + backupDir + " non réinstallée.";
                    });
                    if (problem != null) { r.Success = false; r.Message = problem; }
                }
                return r;
            }
            catch (Exception e)
            {
                return new InstallOutcome { Message = "Erreur : " + e.Message };
            }
            finally
            {
                SecureTemp.Delete(work);
            }
        }

        static string GetDownloadUrl(string id)
        {
            var payload = "[{\"size\":0,\"languages\":\"\",\"uidInfo\":\"" + id + "\",\"updateID\":\"" + id + "\"}]";
            var body = "updateIDs=" + Uri.EscapeDataString(payload);

            var req = (HttpWebRequest)WebRequest.Create(DownloadDialogUrl);
            req.Method = "POST";
            req.ContentType = "application/x-www-form-urlencoded";
            req.UserAgent = "RsolvePilotes/1.0";
            req.Timeout = 30000;
            var bytes = Encoding.UTF8.GetBytes(body);
            req.ContentLength = bytes.Length;
            using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);

            string html;
            using (var resp = req.GetResponse())
            using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                html = reader.ReadToEnd();

            var m = Regex.Match(html, @"files\[\d+\]\.url\s*=\s*'([^']+)'", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value;
            m = Regex.Match(html, @"https?://[^'""\s]+\.cab", RegexOptions.IgnoreCase);
            return m.Success ? m.Value : null;
        }
    }
}
