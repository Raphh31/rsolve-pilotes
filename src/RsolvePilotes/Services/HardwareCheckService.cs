using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using RsolvePilotes.Infra;
using RsolvePilotes.Models;

namespace RsolvePilotes.Services
{
    /// <summary>
    /// Vérifie les pilotes que Windows Update ne gère pas bien : carte graphique, chipset, BIOS.
    /// Quand on ne peut pas comparer les versions, on renvoie vers la bonne page officielle.
    /// </summary>
    public static class HardwareCheckService
    {
        const string AmdDriversPage = "https://www.amd.com/fr/support/download/drivers.html";
        const string AmdReleasesApi = "https://api.github.com/repos/nunodxxd/AMD-Software-Adrenalin/releases/latest";
        const string NvidiaDriversPage = "https://www.nvidia.com/fr-fr/drivers/";
        const string NvidiaLookup = "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?func=DriverManualLookup&pfid={0}&osID={1}&dch={2}";
        const string NvidiaGpuData = "https://raw.githubusercontent.com/ZenitH-AT/nvidia-data/main/gpu-data.json";
        const string NvidiaOsData = "https://raw.githubusercontent.com/ZenitH-AT/nvidia-data/main/os-data.json";
        const string IntelDsa = "https://www.intel.fr/content/www/fr/fr/support/detect.html";

        public static List<LinkCheckItem> CheckAll(SystemInfo sys, Action<string> log)
        {
            var list = new List<LinkCheckItem>();

            foreach (var gpu in sys.Gpus)
            {
                var name = gpu.Name ?? "";
                try
                {
                    if (name.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0)
                        list.Add(CheckNvidia(gpu, sys));
                    else if (name.IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0
                             || name.IndexOf("Radeon", StringComparison.OrdinalIgnoreCase) >= 0)
                        list.Add(CheckAmd(gpu));
                    else if (name.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0)
                        list.Add(CheckIntelGpu(gpu));
                    else if (name.IndexOf("Basic", StringComparison.OrdinalIgnoreCase) >= 0
                             || name.IndexOf("de base", StringComparison.OrdinalIgnoreCase) >= 0)
                        list.Add(new LinkCheckItem
                        {
                            Category = "Carte graphique",
                            Name = name,
                            Status = CheckStatus.Warning,
                            Note = "Aucun vrai pilote graphique installé. Lance une recherche Windows Update ou installe le pilote du fabricant.",
                        });
                }
                catch (Exception ex)
                {
                    log?.Invoke("Vérif GPU " + name + " : " + ex.Message);
                    list.Add(new LinkCheckItem
                    {
                        Category = "Carte graphique",
                        Name = name,
                        Installed = gpu.DriverVersion,
                        Status = CheckStatus.Error,
                        Note = "Impossible de vérifier en ligne (" + ex.Message + ").",
                        Url = GuessGpuPage(name),
                        UrlLabel = "Page officielle",
                    });
                }
            }

            list.Add(CheckChipset(sys));
            list.Add(CheckBoard(sys));
            return list;
        }

        // ---------- AMD ----------

        static LinkCheckItem CheckAmd(GpuInfo gpu)
        {
            var item = new LinkCheckItem
            {
                Category = "Carte graphique AMD",
                Name = gpu.Name,
                Installed = gpu.DriverVersion,
                Url = AmdProductPage(gpu.Name),
                UrlLabel = "Page officielle AMD",
                Url2 = AmdDriversPage,
                Url2Label = "Outil Auto-detect AMD",
            };

            // Miroir GitHub des notes de version Adrenalin (non officiel) : donne la version DriverStore
            var release = Http.GetJson(AmdReleasesApi);
            var tag = Json.Str(release, "tag_name");
            var body = Json.Str(release, "body");

            var stores = Regex.Matches(body, @"Driver\s*Store\s*Version\s*([\d\.]+)", RegexOptions.IgnoreCase)
                .Cast<Match>()
                .Select(m => Versions.Parse(m.Groups[1].Value))
                .Where(v => v != null)
                .ToList();

            var installed = Versions.Parse(gpu.DriverVersion);
            if (stores.Count == 0 || installed == null)
            {
                item.Status = CheckStatus.Info;
                item.Latest = string.IsNullOrEmpty(tag) ? "" : "Adrenalin " + tag;
                item.Note = "Version comparée impossible, vérifie sur la page AMD.";
                return item;
            }

            // Adrenalin contient plusieurs branches : 32.0.32xxx (RDNA 3/4) et 32.0.21xxx (RDNA 1/2,
            // dont la partie graphique des Ryzen). On compare avec la branche la plus proche de la version installée.
            var sameFamily = stores.Where(v => v.Major == installed.Major).ToList();
            if (sameFamily.Count == 0)
            {
                item.Status = CheckStatus.Info;
                item.Latest = "Adrenalin " + tag;
                item.Note = "Ta carte est peut-être sur une branche de pilotes plus ancienne. Vérifie sur la page AMD.";
                return item;
            }

            var latest = sameFamily.OrderBy(v => Math.Abs((long)v.Build - installed.Build)).First();
            if (IsIntegratedAmd(gpu.Name))
            {
                item.Category = "Graphique intégré AMD (processeur)";
                item.Url2 = "";
                item.Url = AmdDriversPage;
            }
            item.Latest = "Adrenalin " + tag + " (" + latest + ")";
            if (latest > installed)
            {
                item.Status = CheckStatus.Update;
                item.Note = "Une version plus récente d'Adrenalin est sortie. Télécharge-la sur la page officielle.";
            }
            else
            {
                item.Status = CheckStatus.UpToDate;
                item.Note = "Tu as la dernière version d'Adrenalin.";
            }
            return item;
        }

        /// <summary>"AMD Radeon(TM) Graphics" sans numéro de modèle = partie graphique du processeur.</summary>
        static bool IsIntegratedAmd(string name)
            => !Regex.IsMatch(name ?? "", @"\b(RX|R[579]|Vega \d|Pro W?\d|HD \d)\b", RegexOptions.IgnoreCase)
               && Regex.IsMatch(name ?? "", @"Radeon\s*(\(TM\)|™)?\s*(\d+M?\s*)?Graphics", RegexOptions.IgnoreCase);

        static string AmdProductPage(string name)
        {
            // Ex : "AMD Radeon RX 7800 XT" -> .../radeon-rx/radeon-rx-7000-series/amd-radeon-rx-7800-xt.html
            var m = Regex.Match(name ?? "", @"Radeon\s+RX\s+(\d)(\d{3})\s*(XTX|XT|GRE)?", RegexOptions.IgnoreCase);
            if (!m.Success) return AmdDriversPage;
            var series = "radeon-rx-" + m.Groups[1].Value + "000-series";
            var model = "amd-radeon-rx-" + m.Groups[1].Value + m.Groups[2].Value;
            if (m.Groups[3].Success) model += "-" + m.Groups[3].Value.ToLowerInvariant();
            return "https://www.amd.com/en/support/downloads/drivers.html/graphics/radeon-rx/" + series + "/" + model + ".html";
        }

        // ---------- NVIDIA ----------

        static LinkCheckItem CheckNvidia(GpuInfo gpu, SystemInfo sys)
        {
            var item = new LinkCheckItem
            {
                Category = "Carte graphique NVIDIA",
                Name = gpu.Name,
                Url2 = NvidiaDriversPage,
                Url2Label = "Page pilotes NVIDIA",
            };

            // Version NVIDIA = 5 derniers chiffres de la version Windows (32.0.15.6094 -> 560.94)
            var digits = (gpu.DriverVersion ?? "").Replace(".", "");
            if (digits.Length >= 5)
            {
                var last5 = digits.Substring(digits.Length - 5);
                item.Installed = last5.Substring(0, 3) + "." + last5.Substring(3);
            }

            var clean = Regex.Match(gpu.Name,
                @"(?<=NVIDIA )(.*(?= \([A-Z]+\))|.*(?= [0-9]+GB)|.*(?= COLLECTORS EDITION)|.*(?= with Max-Q Design)|.*)");
            var gpuName = clean.Success ? clean.Value.Replace("Super", "SUPER").Trim() : gpu.Name;

            var gpuData = Http.GetJson(NvidiaGpuData);
            var family = Json.Get(gpuData, sys.IsLaptop ? "notebook" : "desktop");
            var pfid = Json.Str(family, gpuName);
            if (string.IsNullOrEmpty(pfid))
            {
                item.Status = CheckStatus.Info;
                item.Note = "Modèle non reconnu automatiquement, vérifie sur la page NVIDIA.";
                item.Url = NvidiaDriversPage;
                item.UrlLabel = "Page pilotes NVIDIA";
                item.Url2 = "";
                return item;
            }

            var osVersion = OsInfo.Version.Major + "." + OsInfo.Version.Minor;
            var bits = Environment.Is64BitOperatingSystem ? "64" : "32";
            string osId = "";
            if (Http.GetJson(NvidiaOsData) is object[] oses)
            {
                foreach (var os in oses)
                {
                    if (Json.Str(os, "code") == osVersion && Json.Str(os, "name").Contains(bits))
                    {
                        osId = Json.Str(os, "id");
                        break;
                    }
                }
            }
            if (string.IsNullOrEmpty(osId)) osId = "57"; // Windows 10/11 64 bits

            bool dch = false;
            if (OsInfo.Build >= 10240)
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\nvlddmkm"))
                    dch = key?.GetValue("DCHUVen") != null;
            }

            var payload = Http.GetJson(string.Format(NvidiaLookup, pfid, osId, dch ? 1 : 0));
            var ids = Json.Arr(payload, "IDS");
            if (ids.Length == 0)
            {
                item.Status = CheckStatus.Info;
                item.Note = "Aucun pilote trouvé pour ce système, vérifie sur la page NVIDIA.";
                item.Url = NvidiaDriversPage;
                item.UrlLabel = "Page pilotes NVIDIA";
                item.Url2 = "";
                return item;
            }

            var info = Json.Get(ids[0], "downloadInfo");
            var latest = Json.Str(info, "Version");
            item.Latest = latest;
            item.IsWhql = Json.Str(info, "IsWHQL") == "1";
            item.Url = Json.Str(info, "DownloadURL");
            item.UrlLabel = "Télécharger le pilote";

            var vI = Versions.Parse(item.Installed);
            var vL = Versions.Parse(latest);
            if (vI != null && vL != null && vL > vI)
            {
                item.Status = CheckStatus.Update;
                item.Note = "Nouveau pilote dispo. À l'installation, choisis « Pilote graphique seul » si tu ne veux pas l'appli NVIDIA.";
            }
            else
            {
                item.Status = CheckStatus.UpToDate;
                item.Note = "Tu as le dernier pilote NVIDIA.";
            }
            if (string.IsNullOrEmpty(item.Url)) { item.Url = NvidiaDriversPage; item.UrlLabel = "Page pilotes NVIDIA"; item.Url2 = ""; }
            return item;
        }

        // ---------- Intel ----------

        static LinkCheckItem CheckIntelGpu(GpuInfo gpu) => new LinkCheckItem
        {
            Category = "Carte graphique Intel",
            Name = gpu.Name,
            Installed = gpu.DriverVersion,
            Status = CheckStatus.Info,
            Note = "Sur un PC portable de marque, préfère le pilote du fabricant du PC. Sinon, l'outil Intel détecte tout.",
            Url = IntelDsa,
            UrlLabel = "Intel Driver & Support",
        };

        static string GuessGpuPage(string name)
        {
            if (name.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0) return NvidiaDriversPage;
            if (name.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0) return IntelDsa;
            return AmdProductPage(name);
        }

        // ---------- Chipset ----------

        static LinkCheckItem CheckChipset(SystemInfo sys)
        {
            if (sys.IsAmdCpu)
                return new LinkCheckItem
                {
                    Category = "Chipset",
                    Name = "Chipset AMD (" + sys.Cpu + ")",
                    Status = CheckStatus.Info,
                    Note = "Le pilote chipset AMD se télécharge sur le site AMD : choisis Chipsets puis ton socket (AM4, AM5…).",
                    Url = AmdDriversPage,
                    UrlLabel = "Pilotes chipset AMD",
                };
            if (sys.IsIntelCpu)
                return new LinkCheckItem
                {
                    Category = "Chipset",
                    Name = "Chipset Intel (" + sys.Cpu + ")",
                    Status = CheckStatus.Info,
                    Note = "Windows Update gère bien le chipset Intel. L'outil Intel peut compléter.",
                    Url = IntelDsa,
                    UrlLabel = "Intel Driver & Support",
                };
            return new LinkCheckItem { Category = "Chipset", Name = sys.Cpu, Status = CheckStatus.Info, Note = "Processeur non reconnu." };
        }

        // ---------- Carte mère / BIOS ----------

        static LinkCheckItem CheckBoard(SystemInfo sys)
        {
            var maker = sys.BoardManufacturer ?? "";
            var product = sys.BoardProduct ?? "";
            var item = new LinkCheckItem
            {
                Category = sys.IsLaptop ? "PC portable / BIOS" : "Carte mère / BIOS",
                Name = (FriendlyMaker(maker) + " " + product).Trim(),
                Installed = "BIOS " + sys.BiosVersion + (sys.BiosDate.HasValue ? " du " + Format.Date(sys.BiosDate) : ""),
                Status = CheckStatus.Info,
                UrlLabel = "Page support",
            };

            if (sys.BiosDate.HasValue && (DateTime.Now - sys.BiosDate.Value).TotalDays > 730)
            {
                item.Status = CheckStatus.Warning;
                item.Note = "BIOS de plus de 2 ans : regarde s'il existe une mise à jour (stabilité, sécurité, compatibilité).";
            }
            else
            {
                item.Note = "Pilotes LAN, Wi-Fi, audio et BIOS du fabricant.";
            }

            // Modèle sans le code entre parenthèses : "B650M GAMING PLUS WIFI (MS-7E24)" -> "B650M GAMING PLUS WIFI"
            var model = Regex.Replace(product, @"\s*\(.*?\)", "").Trim();
            var pcModel = (sys.PcModel ?? "").Trim();
            var m = maker.ToLowerInvariant();
            var pcMaker = (sys.PcManufacturer ?? "").ToLowerInvariant();

            if (sys.IsLaptop || IsOem(pcMaker))
            {
                item.Name = (sys.PcManufacturer + " " + pcModel).Trim();
                item.Url = OemSupportUrl(pcMaker, pcModel);
            }
            else if (m.Contains("micro-star") || m.Contains("msi"))
                item.Url = "https://www.msi.com/search/" + Uri.EscapeDataString(model);
            else if (m.Contains("asus"))
                item.Url = "https://www.asus.com/fr/searchresult?searchType=support&searchKey=" + Uri.EscapeDataString(model);
            else if (m.Contains("gigabyte"))
                item.Url = "https://www.gigabyte.com/fr/Search?kw=" + Uri.EscapeDataString(model);
            else if (m.Contains("asrock"))
                item.Url = "https://www.asrock.com/mb/index.fr.asp";
            else
                item.Url = Google(maker + " " + model + " pilotes BIOS support");

            item.Url2 = Google(item.Name + " pilotes BIOS support");
            item.Url2Label = "Recherche Google";
            return item;
        }

        static bool IsOem(string pcMaker)
            => new[] { "dell", "hewlett", "hp", "lenovo", "acer", "toshiba", "dynabook", "fujitsu", "samsung", "medion" }
                .Any(pcMaker.Contains);

        static string OemSupportUrl(string pcMaker, string model)
        {
            if (pcMaker.Contains("dell")) return "https://www.dell.com/support/home/fr-fr";
            if (pcMaker.Contains("hewlett") || pcMaker.StartsWith("hp")) return "https://support.hp.com/fr-fr/drivers";
            if (pcMaker.Contains("lenovo")) return "https://pcsupport.lenovo.com/fr/fr";
            if (pcMaker.Contains("acer")) return "https://www.acer.com/fr-fr/support/drivers-and-manuals";
            if (pcMaker.Contains("asus")) return "https://www.asus.com/fr/searchresult?searchType=support&searchKey=" + Uri.EscapeDataString(model);
            if (pcMaker.Contains("msi") || pcMaker.Contains("micro-star")) return "https://www.msi.com/search/" + Uri.EscapeDataString(model);
            return Google(pcMaker + " " + model + " pilotes support");
        }

        static string FriendlyMaker(string maker)
        {
            if (maker.IndexOf("Micro-Star", StringComparison.OrdinalIgnoreCase) >= 0) return "MSI";
            if (maker.IndexOf("ASUSTeK", StringComparison.OrdinalIgnoreCase) >= 0) return "ASUS";
            if (maker.IndexOf("Gigabyte", StringComparison.OrdinalIgnoreCase) >= 0) return "Gigabyte";
            return maker;
        }

        static string Google(string q) => "https://www.google.com/search?q=" + Uri.EscapeDataString(q.Trim());
    }
}
