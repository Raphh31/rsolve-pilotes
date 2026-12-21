using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using RsolvePilotes.Infra;
using RsolvePilotes.Models;

namespace RsolvePilotes.Services
{
    /// <summary>Un paquet de pilote encore présent sur le PC (magasin de pilotes de Windows, oemNN.inf).</summary>
    public class StoreDriver
    {
        public string Inf = "";          // oemNN.inf
        public string MatchedId = "";    // identifiant du périphérique qu'il prend en charge
        public string Version = "";
        public DateTime? Date;
        public string Provider = "";
        public string Text => Provider + " " + Version + (Date.HasValue ? " du " + Format.Date(Date) : "");
    }

    /// <summary>État d'un périphérique pour la réparation.</summary>
    public class DeviceState
    {
        public string Name = "";
        public string InstanceId = "";
        public string Class = "";
        public string[] HardwareIds = new string[0];
        public string[] CompatibleIds = new string[0];
        public bool Present = true;
        public int Problem;
        public DateTime? RemovedOn;         // appareil disparu : date de sa disparition (si Windows la connaît)
        public string DriverVersion = "";
        public string DriverInf = "";
        public string DriverProvider = "";
        public DateTime? DriverDate;
        public HistoryEntry RsolveChange;   // dernière installation faite par Rsolve sur ce périphérique, sur ce PC
        public StoreDriver Previous;        // pilote d'avant encore présent sur le PC
        public bool Missing;                // matériel interne qui n'est plus détecté (sans remplaçant)

        public bool Working => Present && Problem == 0;
        public bool UsesWindowsDriver => DriverInf.Length > 0 && !DriverInf.StartsWith("oem", StringComparison.OrdinalIgnoreCase);

        public string StateText
        {
            get
            {
                if (Missing) return "N'est plus détecté" + (RemovedOn.HasValue ? " depuis le " + RemovedOn.Value.ToString("dd/MM/yyyy à HH:mm") : "");
                if (!Present) return "Absent (débranché ou ancien matériel)";
                return DeviceRules.ProblemText(Problem);
            }
        }

        public string DriverText
            => DriverVersion.Length == 0 ? "" : (DriverProvider.Length > 0 ? DriverProvider + " " : "") + DriverVersion + (DriverDate.HasValue ? " du " + Format.Date(DriverDate) : "");
    }

    public class DeviceDiagnosis
    {
        public DeviceKind Kind;
        public List<DeviceState> Devices = new List<DeviceState>();
        public List<string> Findings = new List<string>();
        public List<string> StoppedServices = new List<string>();
        public bool Ok;
    }

    public class RepairOptions
    {
        public bool EnableDisabled = true;   // réactiver les périphériques désactivés de la famille
        public bool AllowRollback = true;    // remettre le pilote d'avant si le périphérique reste en panne
        public bool AllowOnline = true;      // chercher un pilote sur Windows Update / Catalogue si aucun n'est présent
    }

    /// <summary>
    /// Réparation d'un périphérique disparu ou en panne (son, Wi-Fi, Bluetooth…), dans l'ordre de ce que ferait
    /// un technicien : services, réactivation, nouvelle détection du matériel, réinstallation de l'appareil,
    /// pilote manquant cherché sur le PC puis en ligne, retour au pilote d'avant. Chaque étape est vérifiée
    /// et on s'arrête dès que la famille fonctionne de nouveau.
    /// </summary>
    public static class DeviceRepairService
    {
        // =====================================================================
        //  Lecture
        // =====================================================================

        static string[] Arr(ManagementBaseObject o, string prop) => Wmi.Raw(o, prop) as string[] ?? new string[0];

        /// <summary>Périphériques de la famille, présents ou non (les absents viennent de l'historique de Windows).</summary>
        public static List<DeviceState> ReadDevices(DeviceKind kind)
        {
            var list = new List<DeviceState>();
            List<ManagementBaseObject> rows;
            bool hasPresent = true;
            try
            {
                rows = Wmi.Query("SELECT Name, DeviceID, PNPClass, HardwareID, CompatibleID, ConfigManagerErrorCode, Present FROM Win32_PnPEntity");
            }
            catch
            {
                // Windows 7 : pas de propriété Present (et seulement les appareils branchés)
                hasPresent = false;
                rows = Wmi.Query("SELECT Name, DeviceID, PNPClass, HardwareID, CompatibleID, ConfigManagerErrorCode FROM Win32_PnPEntity");
            }
            foreach (var r in rows)
            {
                var hw = Arr(r, "HardwareID");
                var compat = Arr(r, "CompatibleID");
                var name = Wmi.Str(r, "Name");
                var cls = Wmi.Str(r, "PNPClass");
                if (!DeviceRules.IsKind(kind, cls, hw, compat, name)) continue;
                int.TryParse(Wmi.Str(r, "ConfigManagerErrorCode"), out var code);
                var present = !hasPresent || !string.Equals(Wmi.Str(r, "Present"), "False", StringComparison.OrdinalIgnoreCase);
                list.Add(new DeviceState
                {
                    Name = string.IsNullOrEmpty(name) ? "Périphérique inconnu" : name,
                    InstanceId = Wmi.Str(r, "DeviceID"),
                    Class = cls,
                    HardwareIds = hw,
                    CompatibleIds = compat,
                    Present = present,
                    Problem = present ? code : 0,
                });
            }

            // Pilote en place (présents seulement)
            try
            {
                var byId = list.Where(d => d.Present).ToDictionary(d => d.InstanceId, StringComparer.OrdinalIgnoreCase);
                foreach (var r in Wmi.Query("SELECT DeviceID, DriverVersion, DriverDate, DriverProviderName, InfName FROM Win32_PnPSignedDriver"))
                {
                    if (!byId.TryGetValue(Wmi.Str(r, "DeviceID"), out var d)) continue;
                    d.DriverVersion = Wmi.Str(r, "DriverVersion");
                    d.DriverDate = Wmi.Date(Wmi.Str(r, "DriverDate"));
                    d.DriverProvider = Wmi.Str(r, "DriverProviderName");
                    d.DriverInf = Wmi.Str(r, "InfName");
                }
            }
            catch { }

            // Matériel interne absent sans remplaçant : il a « disparu »
            var presentBases = new HashSet<string>(list.Where(d => d.Present).Select(d => DeviceRules.BaseId(d.HardwareIds)), StringComparer.OrdinalIgnoreCase);
            foreach (var d in list.Where(x => !x.Present && DeviceRules.IsInternal(x.HardwareIds)))
            {
                if (presentBases.Contains(DeviceRules.BaseId(d.HardwareIds))) continue;   // ancienne entrée, le matériel est là sous une autre
                d.RemovedOn = LastRemoval(d.InstanceId);
                // Retiré il y a longtemps : ancien matériel (carte changée…), pas une panne récente
                d.Missing = !d.RemovedOn.HasValue || d.RemovedOn.Value > DateTime.Now.AddDays(-90);
            }

            // On ne garde que ce qui compte : le matériel présent et ce qui a disparu (pas les vieux souvenirs USB)
            return list.Where(d => d.Present || d.Missing)
                .OrderBy(d => d.Working ? 2 : d.Missing ? 0 : 1).ThenBy(d => d.Name).ToList();
        }

        /// <summary>Date à laquelle Windows a vu le périphérique disparaître (Windows 10 et plus).</summary>
        static DateTime? LastRemoval(string instanceId)
        {
            try
            {
                using (var o = new ManagementObject("Win32_PnPEntity.DeviceID='" + instanceId.Replace("\\", "\\\\").Replace("'", "\\'") + "'"))
                {
                    var inParams = o.GetMethodParameters("GetDeviceProperties");
                    inParams["devicePropertyKeys"] = new[] { "DEVPKEY_Device_LastRemovalDate" };
                    var outParams = o.InvokeMethod("GetDeviceProperties", inParams, null);
                    foreach (ManagementBaseObject p in (outParams?["deviceProperties"] as ManagementBaseObject[]) ?? new ManagementBaseObject[0])
                    {
                        var data = p["Data"];
                        if (data is DateTime dt) return dt;
                        if (data is string s && s.Length >= 14) return ManagementDateTimeConverter.ToDateTime(s);
                    }
                }
            }
            catch { }
            return null;
        }

        // ---------- Magasin de pilotes ----------

        class StoreInf
        {
            public string Name, Version, Provider;
            public HashSet<string> Ids;
            public DateTime? Date;
        }

        /// <summary>Paquets de pilotes tiers encore sur le PC (C:\Windows\INF\oemNN.inf).</summary>
        static List<StoreInf> ReadStore()
        {
            var list = new List<StoreInf>();
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF");
                foreach (var f in Directory.GetFiles(dir, "oem*.inf"))
                {
                    try
                    {
                        var text = File.ReadAllText(f);
                        var (date, version) = DeviceRules.ParseDriverVer(text);
                        list.Add(new StoreInf { Name = Path.GetFileName(f), Ids = DeviceRules.InfIds(text), Version = version, Date = date, Provider = DeviceRules.ParseProvider(text) });
                    }
                    catch { }
                }
            }
            catch { }
            return list;
        }

        static List<StoreDriver> StoreMatches(List<StoreInf> store, DeviceState d)
        {
            // Identifiants précis seulement : jamais une classe générique (le pilote serait forcé sur d'autres appareils)
            var ids = d.HardwareIds.Concat(d.CompatibleIds).Where(DeviceRules.IsSpecificId).ToArray();
            var result = new List<StoreDriver>();
            if (ids.Length == 0 || !DeviceRules.SafeToReinstall(d.Class, d.HardwareIds.Concat(d.CompatibleIds).ToArray(), d.Name)) return result;
            foreach (var s in store)
            {
                var m = DeviceRules.InfMatch(s.Ids, ids, false);
                if (m != null) result.Add(new StoreDriver { Inf = s.Name, MatchedId = m, Version = s.Version, Date = s.Date, Provider = s.Provider });
            }
            return result;
        }

        // =====================================================================
        //  Diagnostic
        // =====================================================================

        static string[] ServicesOf(DeviceKind kind)
        {
            switch (kind)
            {
                case DeviceKind.Son: return new[] { "AudioEndpointBuilder", "Audiosrv" };
                case DeviceKind.Reseau: return new[] { "WlanSvc", "Dhcp", "NlaSvc" };
                case DeviceKind.Bluetooth: return new[] { "bthserv" };
                default: return new string[0];
            }
        }

        static string ServiceLabel(string s)
        {
            switch (s.ToLowerInvariant())
            {
                case "audiosrv": return "Audio Windows";
                case "audioendpointbuilder": return "Générateur de points de terminaison audio";
                case "wlansvc": return "Configuration automatique WLAN (Wi-Fi)";
                case "dhcp": return "Client DHCP";
                case "nlasvc": return "Connaissance des emplacements réseau";
                case "bthserv": return "Prise en charge Bluetooth";
                default: return s;
            }
        }

        /// <summary>Services qui ne démarrent qu'à la demande : arrêtés, c'est normal ; seulement s'ils sont désactivés.</summary>
        static bool OnDemand(string name) => string.Equals(name, "bthserv", StringComparison.OrdinalIgnoreCase);

        /// <summary>Le service est-il dans son état normal ? (exists : faux s'il n'existe pas, ex. pas de Wi-Fi)</summary>
        static bool ServiceRunning(string name, out bool exists)
        {
            exists = false;
            try
            {
                var s = Wmi.Query("SELECT State, StartMode FROM Win32_Service WHERE Name='" + name + "'").FirstOrDefault();
                if (s == null) return true;
                exists = true;
                if (OnDemand(name)) return !string.Equals(Wmi.Str(s, "StartMode"), "Disabled", StringComparison.OrdinalIgnoreCase);
                return string.Equals(Wmi.Str(s, "State"), "Running", StringComparison.OrdinalIgnoreCase);
            }
            catch { return true; }
        }

        public static DeviceDiagnosis Diagnose(DeviceKind kind)
        {
            var dg = new DeviceDiagnosis { Kind = kind, Devices = ReadDevices(kind) };
            var store = ReadStore();
            List<HistoryEntry> history;
            try { history = HistoryService.Load().Where(h => string.Equals(h.Computer, Environment.MachineName, StringComparison.OrdinalIgnoreCase)).ToList(); }
            catch { history = new List<HistoryEntry>(); }

            foreach (var d in dg.Devices)
            {
                d.RsolveChange = history.Where(h => h.Success && string.Equals(h.Device, d.Name, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(h => h.Date).FirstOrDefault();
                // « Version d'avant » : pour tout le matériel d'une famille, pour les appareils en panne seulement avec « Tout »
                if (d.Present && (kind != DeviceKind.Tout || !d.Working))
                    d.Previous = DeviceRules.PickPrevious(StoreMatches(store, d), s => s.Version, s => s.Inf, d.DriverInf, d.DriverVersion);
            }

            foreach (var s in ServicesOf(kind))
                if (!ServiceRunning(s, out var exists) && exists) dg.StoppedServices.Add(s);

            var label = DeviceRules.Label(kind).ToLowerInvariant();
            var present = dg.Devices.Where(d => d.Present).ToList();
            var broken = present.Where(d => !d.Working).ToList();
            var missing = dg.Devices.Where(d => d.Missing).ToList();

            foreach (var d in missing)
                dg.Findings.Add("« " + d.Name + " » n'est plus détecté par Windows" + (d.RemovedOn.HasValue ? " depuis le " + d.RemovedOn.Value.ToString("dd/MM/yyyy à HH:mm") : "") + ".");
            foreach (var d in broken)
                dg.Findings.Add("« " + d.Name + " » : " + DeviceRules.ProblemText(d.Problem).ToLowerInvariant() + ".");
            foreach (var s in dg.StoppedServices)
                dg.Findings.Add("Le service « " + ServiceLabel(s) + " » est " + (OnDemand(s) ? "désactivé." : "arrêté."));
            foreach (var d in dg.Devices.Where(x => x.RsolveChange != null && x.RsolveChange.Date > DateTime.Now.AddDays(-60) && (!x.Working)))
                dg.Findings.Add("Rsolve a installé un pilote sur « " + d.Name + " » le " + d.RsolveChange.DateText + " (" + d.RsolveChange.VersionLine + ") : cause probable.");

            if (kind == DeviceKind.Son)
            {
                // Puce son disparue alors que son contrôleur fonctionne : pilote du contrôleur (Intel Smart Sound) en cause
                if (missing.Any(d => d.HardwareIds.Any(h => h.StartsWith(@"HDAUDIO\", StringComparison.OrdinalIgnoreCase))))
                {
                    var controller = present.FirstOrDefault(d => DeviceRules.IsAudioController(d.HardwareIds, d.CompatibleIds));
                    if (controller != null)
                        dg.Findings.Add("La puce son a disparu alors que le contrôleur « " + controller.Name + " » est là : son pilote (" + controller.DriverText + ") ne la détecte plus. "
                                        + "C'est typique d'une mise à jour du pilote Intel Smart Sound ou du contrôleur qui ne va pas avec le pilote Realtek du fabricant.");
                }
                if (!present.Any(d => d.Working && DeviceRules.IsAudioOutput(d.HardwareIds)))
                    dg.Findings.Add("Aucune puce son ne fonctionne : Windows affichera « Aucun périphérique de sortie audio n'est installé ».");
                foreach (var d in present.Where(x => x.Working && x.UsesWindowsDriver && DeviceRules.IsAudioOutput(x.HardwareIds) && x.Previous != null))
                    dg.Findings.Add("« " + d.Name + " » utilise le pilote générique de Windows alors que celui du fabricant (" + d.Previous.Text + ") est encore sur le PC.");
            }
            if (kind == DeviceKind.Affichage && present.Any(d => d.UsesWindowsDriver && d.DriverInf.Equals("display.inf", StringComparison.OrdinalIgnoreCase) || d.Name.IndexOf("Basic Display", StringComparison.OrdinalIgnoreCase) >= 0 || d.Name.IndexOf("de base Microsoft", StringComparison.OrdinalIgnoreCase) >= 0))
                dg.Findings.Add("La carte graphique utilise le pilote de base de Microsoft (pas d'accélération) : installe le pilote AMD, NVIDIA ou Intel depuis le module Pilotes.");
            if (present.Count == 0 && missing.Count == 0 && kind != DeviceKind.Tout)
                dg.Findings.Add("Aucun périphérique « " + label + " » détecté : désactivé dans le BIOS, mode avion matériel, ou panne.");

            dg.Ok = broken.Count == 0 && missing.Count == 0 && dg.StoppedServices.Count == 0
                    && (present.Count > 0 || kind == DeviceKind.Tout)
                    && !(kind == DeviceKind.Son && dg.Findings.Any(f => f.StartsWith("Aucune puce son")));
            if (dg.Ok) dg.Findings.Insert(0, "Tout fonctionne côté " + label + " : " + present.Count + " périphérique(s) en état de marche.");
            return dg;
        }

        // =====================================================================
        //  Réparation
        // =====================================================================

        public static DeviceDiagnosis Repair(DeviceKind kind, RepairOptions opt, Action<string> log)
        {
            var label = DeviceRules.Label(kind).ToLowerInvariant();
            var dg = Diagnose(kind);
            if (dg.Ok && kind != DeviceKind.Tout) log("Rien d'anormal détecté, réparation quand même (nouvelle détection et services).");

            log("Point de restauration…");
            log(BackupService.CreateRestorePoint("Rsolve - avant réparation : " + label).Message);

            // 1. Services nécessaires
            foreach (var s in ServicesOf(kind))
            {
                ServiceRunning(s, out var exists);
                if (exists) EnsureService(s, log);
            }

            // 2. Appareils désactivés
            if (opt.EnableDisabled)
                foreach (var d in dg.Devices.Where(x => x.Present && x.Problem == 22))
                    log(Enable(d.InstanceId) ? "Réactivé : " + d.Name : "Réactivation impossible : " + d.Name);

            // 3. Nouvelle détection du matériel (avec nouvel essai d'installation des pilotes qui avaient échoué)
            if (Step(kind, "Nouvelle détection du matériel…", log, Rescan)) return Finish(kind, log);

            // 4. Réinstallation des appareils en panne (le pilote reste sur le PC, Windows le remet proprement)
            var failing = ReadDevices(kind).Where(d => d.Present && DeviceRules.ReinstallHelps(d.Problem)
                && DeviceRules.SafeToReinstall(d.Class, d.HardwareIds.Concat(d.CompatibleIds).ToArray(), d.Name)).ToList();
            foreach (var d in ReadDevices(kind).Where(d => d.Present && DeviceRules.ReinstallHelps(d.Problem)).Except(failing, new SameDevice()))
                log("« " + d.Name + " » : périphérique de stockage ou système, pas touché par sécurité (à voir dans le Gestionnaire de périphériques).");
            if (failing.Count > 0)
            {
                foreach (var d in failing)
                    log(Uninstall(d.InstanceId) ? "Désinstallé pour être réinstallé : " + d.Name : "Désinstallation impossible : " + d.Name);
                if (Step(kind, "Réinstallation par Windows…", log, Rescan)) return Finish(kind, log);
            }

            // 5. Son : la puce a disparu. On efface son entrée fantôme puis on relance la détection.
            if (kind == DeviceKind.Son || kind == DeviceKind.Tout)
            {
                var gone = ReadDevices(kind).Where(d => d.Missing && d.HardwareIds.Any(h => h.StartsWith(@"HDAUDIO\", StringComparison.OrdinalIgnoreCase) || h.StartsWith(@"INTELAUDIO\", StringComparison.OrdinalIgnoreCase))).ToList();
                if (gone.Count > 0)
                {
                    foreach (var d in gone) log(Uninstall(d.InstanceId) ? "Ancienne entrée effacée : " + d.Name : "Entrée impossible à effacer : " + d.Name);
                    if (Step(kind, "Nouvelle détection de la puce son…", log, Rescan)) return Finish(kind, log);
                }
            }

            // 6. Pilote manquant : sur le PC d'abord (déjà fait par la détection), puis en ligne
            var noDriver = ReadDevices(kind).Where(d => d.Present && DeviceRules.NeedsDriver(d.Problem)).ToList();
            if (noDriver.Count > 0 && opt.AllowOnline)
            {
                InstallOnline(noDriver, log);
                if (Step(kind, "Vérification…", log, Rescan)) return Finish(kind, log);
            }

            // 7. Retour au pilote d'avant : appareils toujours en panne, puis (son) contrôleur modifié récemment
            if (opt.AllowRollback)
            {
                var now = Diagnose(kind);
                var targets = now.Devices.Where(d => d.Present && d.Previous != null && (DeviceRules.RollbackHelps(d.Problem) || DeviceRules.ReinstallHelps(d.Problem))).ToList();
                if (now.Devices.Any(d => d.Missing && DeviceRules.IsAudioOutput(d.HardwareIds)))
                {
                    // La puce son a disparu alors que son contrôleur marche : c'est le pilote du contrôleur
                    // (Intel Smart Sound…) qui ne la détecte plus. On remet celui d'avant, encore sur le PC.
                    targets.AddRange(now.Devices.Where(d => d.Present && d.Working && d.Previous != null
                        && DeviceRules.IsAudioController(d.HardwareIds, d.CompatibleIds)));
                }
                // Puce son avec le pilote générique de Windows alors que celui du fabricant est encore là
                targets.AddRange(now.Devices.Where(d => d.Present && d.Working && d.UsesWindowsDriver && d.Previous != null
                    && DeviceRules.IsAudioOutput(d.HardwareIds) && kind == DeviceKind.Son && !now.Ok));
                targets = targets.Distinct().ToList();
                foreach (var d in targets)
                {
                    var err = RollBack(d, log);
                    log(err == null ? "Pilote d'avant remis sur « " + d.Name + " » (" + d.Previous.Text + ")." : "« " + d.Name + " » : " + err);
                }
                if (targets.Count > 0 && Step(kind, "Nouvelle détection…", log, Rescan)) return Finish(kind, log);
            }
            return Finish(kind, log);
        }

        class SameDevice : IEqualityComparer<DeviceState>
        {
            public bool Equals(DeviceState a, DeviceState b) => string.Equals(a?.InstanceId, b?.InstanceId, StringComparison.OrdinalIgnoreCase);
            public int GetHashCode(DeviceState d) => (d.InstanceId ?? "").ToUpperInvariant().GetHashCode();
        }

        /// <summary>Lance une étape puis vérifie : vrai si la famille fonctionne de nouveau.</summary>
        static bool Step(DeviceKind kind, string title, Action<string> log, Action action)
        {
            log(title);
            action();
            Thread.Sleep(4000);   // Windows installe les pilotes en arrière-plan juste après la détection
            var dg = Diagnose(kind);
            if (dg.Ok && kind != DeviceKind.Tout) { log("C'est réparé."); return true; }
            return false;
        }

        static DeviceDiagnosis Finish(DeviceKind kind, Action<string> log)
        {
            if (kind == DeviceKind.Son)
            {
                // Le service audio relit la liste des sorties
                log("Redémarrage du service audio…");
                Proc.Run(OsInfo.SystemTool("net.exe"), "stop AudioEndpointBuilder /y", 60000);
                Proc.Run(OsInfo.SystemTool("net.exe"), "start AudioEndpointBuilder", 60000);
                Proc.Run(OsInfo.SystemTool("net.exe"), "start Audiosrv", 60000);
            }
            var dg = Diagnose(kind);
            log(dg.Ok ? "Résultat : tout fonctionne." : "Résultat : il reste " + dg.Findings.Count + " point(s) à voir.");
            return dg;
        }

        // ---------- Services ----------

        static void EnsureService(string name, Action<string> log)
        {
            try
            {
                var s = Wmi.Query("SELECT State, StartMode FROM Win32_Service WHERE Name='" + name + "'").FirstOrDefault();
                if (s == null) return;
                if (string.Equals(Wmi.Str(s, "StartMode"), "Disabled", StringComparison.OrdinalIgnoreCase))
                {
                    Proc.Run(OsInfo.SystemTool("sc.exe"), "config " + name + " start= " + (OnDemand(name) ? "demand" : "auto"), 30000);
                    log("Service « " + ServiceLabel(name) + " » réactivé (démarrage " + (OnDemand(name) ? "à la demande" : "automatique") + ", comme d'origine).");
                }
                if (!OnDemand(name) && !string.Equals(Wmi.Str(s, "State"), "Running", StringComparison.OrdinalIgnoreCase))
                {
                    var r = Proc.Run(OsInfo.SystemTool("net.exe"), "start " + name, 60000);
                    log(r.ExitCode == 0 || r.ExitCode == 2 ? "Service « " + ServiceLabel(name) + " » démarré." : "Le service « " + ServiceLabel(name) + " » ne démarre pas (code " + r.ExitCode + ").");
                }
            }
            catch (Exception ex) { log("Service " + name + " : " + ex.Message); }
        }

        // ---------- Pilote en ligne ----------

        static void InstallOnline(List<DeviceState> devices, Action<string> log)
        {
            log("Recherche d'un pilote sur Windows Update et le Catalogue Microsoft (une à deux minutes)…");
            try
            {
                var engine = new Engine();
                var a = engine.Analyse((t, d) => { }, s => { });
                foreach (var dev in devices)
                {
                    var ids = new HashSet<string>(dev.HardwareIds.Concat(dev.CompatibleIds), StringComparer.OrdinalIgnoreCase);
                    var keys = new HashSet<string>(dev.HardwareIds.Select(Hw.Key).Where(k => k != null), StringComparer.OrdinalIgnoreCase);
                    var item = a.Updates
                        .Where(u => ids.Contains(u.HardwareId) || (u.IsMissingDriver && keys.Contains(Hw.Key(u.HardwareId) ?? "")))
                        .OrderBy(u => u.IsCatalog ? 1 : 0)   // Windows Update d'abord : proposé par Microsoft pour ce PC précis
                        .FirstOrDefault();
                    if (item == null) { log("Aucun pilote trouvé en ligne pour « " + dev.Name + " »."); continue; }
                    log("Installation de « " + item.Title + " » (" + item.Source + ") pour « " + dev.Name + " »…");
                    var r = engine.Install(item, s => { });
                    log(r.Message);
                }
            }
            catch (Exception ex) { log("Recherche en ligne impossible : " + ex.Message); }
        }

        // ---------- Retour au pilote d'avant ----------

        /// <summary>Remet le pilote d'avant encore présent sur le PC (d.Previous). Retourne null si c'est fait.</summary>
        public static string RollBack(DeviceState d, Action<string> log)
        {
            var p = d.Previous;
            if (p == null) return "pas d'autre version sur le PC.";
            if (!System.Text.RegularExpressions.Regex.IsMatch(p.Inf, @"^oem\d+\.inf$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "nom de paquet inattendu.";
            var published = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", p.Inf);
            var sb = new StringBuilder(1024);
            if (!SetupGetInfDriverStoreLocationW(published, IntPtr.Zero, null, sb, sb.Capacity, out _))
                return "paquet introuvable dans le magasin de pilotes (" + Marshal.GetLastWin32Error() + ").";
            var storeInf = sb.ToString();
            // Le paquet doit être dans le magasin de pilotes de Windows (protégé) : jamais ailleurs
            var storeRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "DriverStore") + "\\";
            if (!Path.GetFullPath(storeInf).StartsWith(storeRoot, StringComparison.OrdinalIgnoreCase)) return "emplacement du paquet inattendu.";
            log?.Invoke("Installation de " + p.Text + " (" + p.Inf + ") sur « " + d.Name + " »…");
            if (!UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, p.MatchedId, storeInf, INSTALLFLAG_FORCE, out var reboot))
                return "installation refusée par Windows (" + Marshal.GetLastWin32Error() + ").";
            HistoryService.Append(new HistoryEntry
            {
                Date = DateTime.Now,
                Computer = Environment.MachineName,
                Device = d.Name,
                OldVersion = d.DriverVersion,
                NewVersion = p.Version,
                Source = "Pilote d'avant (déjà sur le PC)",
                Result = reboot ? "Remis (redémarrage requis)" : "Remis",
                Success = true,
            });
            if (reboot) log?.Invoke("Redémarrage nécessaire pour finir.");
            return null;
        }

        /// <summary>
        /// Remet de force un paquet déjà publié sur le PC (oem12.inf, ou un pilote de Windows comme hdaudio.inf) sur
        /// le matériel qui porte ces identifiants. Le paquet doit être dans le magasin de pilotes de Windows (protégé).
        /// Retourne null si c'est fait, sinon la raison.
        /// </summary>
        public static string ForceStoreDriver(string publishedInf, string[] deviceIds, out bool reboot)
        {
            reboot = false;
            if (!DeviceRules.IsPublishedInfName(publishedInf)) return "nom de paquet inattendu (" + publishedInf + ").";
            var published = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", publishedInf);
            var sb = new StringBuilder(1024);
            if (!SetupGetInfDriverStoreLocationW(published, IntPtr.Zero, null, sb, sb.Capacity, out _))
                return "paquet " + publishedInf + " introuvable dans le magasin de pilotes (" + Marshal.GetLastWin32Error() + ").";
            var storeInf = sb.ToString();
            var storeRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "DriverStore") + "\\";
            if (!Path.GetFullPath(storeInf).StartsWith(storeRoot, StringComparison.OrdinalIgnoreCase)) return "emplacement du paquet inattendu.";
            string text;
            try { text = File.ReadAllText(storeInf); } catch (Exception ex) { return "paquet illisible : " + ex.Message; }
            var id = DeviceRules.InfMatch(text, deviceIds, false);
            if (id == null) return "le paquet " + publishedInf + " ne cite pas ce matériel.";
            if (!UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, id, storeInf, INSTALLFLAG_FORCE, out reboot))
                return "installation refusée par Windows (" + Marshal.GetLastWin32Error() + ").";
            return null;
        }

        // =====================================================================
        //  Windows : détection, activation, désinstallation d'un appareil
        // =====================================================================

        const uint CM_REENUMERATE_SYNCHRONOUS = 0x1;
        const uint CM_REENUMERATE_RETRY_INSTALLATION = 0x2;
        const uint CM_LOCATE_DEVNODE_PHANTOM = 0x1;
        const uint INSTALLFLAG_FORCE = 0x1;

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

        [DllImport("cfgmgr32.dll")]
        static extern int CM_Reenumerate_DevNode(uint devInst, uint flags);

        [DllImport("cfgmgr32.dll")]
        static extern int CM_Enable_DevNode(uint devInst, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", SetLastError = true)]
        static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr hwndParent);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool SetupDiOpenDeviceInfoW(IntPtr set, string instanceId, IntPtr hwnd, uint flags, ref SP_DEVINFO_DATA data);

        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("newdev.dll", SetLastError = true)]
        static extern bool DiUninstallDevice(IntPtr hwnd, IntPtr set, ref SP_DEVINFO_DATA data, uint flags, out bool needReboot);

        [DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr hwnd, string hardwareId, string fullInfPath, uint flags, out bool rebootRequired);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool SetupGetInfDriverStoreLocationW(string fileName, IntPtr altPlatformInfo, string localeName, StringBuilder returnBuffer, int bufferSize, out int requiredSize);

        /// <summary>« Rechercher les modifications sur le matériel » du Gestionnaire de périphériques.</summary>
        public static void Rescan()
        {
            try
            {
                if (CM_Locate_DevNodeW(out var root, null, 0) == 0)
                    CM_Reenumerate_DevNode(root, CM_REENUMERATE_SYNCHRONOUS | CM_REENUMERATE_RETRY_INSTALLATION);
            }
            catch { }
        }

        static bool Enable(string instanceId)
        {
            try { return CM_Locate_DevNodeW(out var dev, instanceId, 0) == 0 && CM_Enable_DevNode(dev, 0) == 0; }
            catch { return false; }
        }

        /// <summary>« Désinstaller l'appareil » sans supprimer le pilote : Windows le réinstalle à la prochaine détection.</summary>
        static bool Uninstall(string instanceId)
        {
            var set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return false;
            try
            {
                var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
                if (!SetupDiOpenDeviceInfoW(set, instanceId, IntPtr.Zero, 0, ref data)) return false;
                return DiUninstallDevice(IntPtr.Zero, set, ref data, 0, out _);
            }
            catch { return false; }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }
    }
}
