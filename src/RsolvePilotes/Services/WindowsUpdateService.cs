using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RsolvePilotes.Infra;
using RsolvePilotes.Models;

namespace RsolvePilotes.Services
{
    /// <summary>
    /// Recherche et installe les pilotes proposés par Windows Update (API officielle WUA).
    /// Ce sont les mêmes pilotes que « Mises à jour facultatives », tous certifiés WHQL.
    /// </summary>
    public class WindowsUpdateService
    {
        dynamic _session;

        dynamic Session
        {
            get
            {
                if (_session == null)
                {
                    var type = Type.GetTypeFromProgID("Microsoft.Update.Session");
                    _session = Activator.CreateInstance(type);
                    _session.ClientApplicationID = "Rsolve Pilotes";
                }
                return _session;
            }
        }

        public List<DriverUpdateItem> Search(List<InstalledDriver> installed)
        {
            var items = new List<DriverUpdateItem>();
            dynamic searcher = Session.CreateUpdateSearcher();
            searcher.Online = true;
            dynamic result = searcher.Search("IsInstalled=0 and Type='Driver' and IsHidden=0");

            foreach (dynamic u in result.Updates)
            {
                var item = new DriverUpdateItem
                {
                    WuUpdate = u,
                    Title = Try(() => (string)u.Title, ""),
                    DriverClass = Try(() => (string)u.DriverClass, ""),
                    Provider = Try(() => (string)u.DriverProvider, ""),
                    Model = Try(() => (string)u.DriverModel, ""),
                    HardwareId = Try(() => (string)u.DriverHardwareID, ""),
                    Date = Try<DateTime?>(() => (DateTime)u.DriverVerDate, null),
                    SizeBytes = Try(() => (long)Convert.ToInt64((object)u.MaxDownloadSize), 0L),
                };
                item.NewVersion = Versions.LastIn(item.Title);

                var match = InstalledDriverService.MatchByHardwareId(installed, item.HardwareId);
                if (match != null)
                {
                    item.InstalledVersion = match.Version;
                    item.InstalledInf = match.InfName;

                    var vNew = Versions.Parse(item.NewVersion);
                    var vOld = Versions.Parse(match.Version);
                    if (vNew != null && vOld != null && vNew <= vOld) item.IsOlderThanInstalled = true;
                    else if (vNew == null && item.Date.HasValue && match.Date.HasValue && item.Date < match.Date)
                        item.IsOlderThanInstalled = true;
                }

                // « Mises à jour facultatives » de Windows : il ne les installe pas seul, c'est voulu
                var optional = Try(() => (bool)u.BrowseOnly, false);
                item.IsOptional = optional;
                // Matériel supposé fonctionner : Engine lève la prudence s'il s'avère sans pilote
                var caution = DeviceRules.UpdateCaution(item.DriverClass, new[] { item.HardwareId }, item.Model + " " + item.Title, true, optional);
                if (match != null && match.DeviceId.Length > 0) item.DeviceId = match.DeviceId;

                if (item.IsOlderThanInstalled)
                {
                    item.Status = "Plus ancien ou identique à celui installé : déconseillé";
                    item.IsSelected = false;
                }
                else if (caution != null)
                {
                    item.IsSensitive = true;
                    item.Status = caution;
                    item.IsSelected = false;
                }
                else
                {
                    item.IsSelected = true;
                }
                items.Add(item);
            }
            return items;
        }

        /// <summary>Télécharge puis installe un pilote. onStatus est appelé à chaque étape.</summary>
        public InstallOutcome Install(DriverUpdateItem item, Action<string> onStatus)
        {
            try
            {
                dynamic u = item.WuUpdate;
                if (!Try(() => (bool)u.EulaAccepted, true)) u.AcceptEula();

                dynamic coll = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.UpdateColl"));
                coll.Add(u);

                if (!Try(() => (bool)u.IsDownloaded, false))
                {
                    onStatus("Téléchargement…");
                    dynamic downloader = Session.CreateUpdateDownloader();
                    downloader.Updates = coll;
                    downloader.Download();
                    if (!Try(() => (bool)u.IsDownloaded, false))
                        return new InstallOutcome { Message = "Échec du téléchargement" };
                }

                onStatus("Installation…");
                dynamic installer = Session.CreateUpdateInstaller();
                installer.Updates = coll;
                dynamic res = installer.Install();
                int code = (int)res.ResultCode;
                bool reboot = Try(() => (bool)res.RebootRequired, false);

                // 2 = réussi, 3 = réussi avec erreurs, 4 = échec, 5 = annulé
                switch (code)
                {
                    case 2: return new InstallOutcome { Success = true, RebootRequired = reboot, Message = reboot ? "Installé (redémarrage requis)" : "Installé" };
                    case 3: return new InstallOutcome { Success = true, RebootRequired = reboot, Message = "Installé avec avertissements" };
                    case 5: return new InstallOutcome { Message = "Installation annulée" };
                    default:
                        int hr = Try(() => (int)res.GetUpdateResult(0).HResult, 0);
                        return new InstallOutcome { Message = "Échec de l'installation" + (hr != 0 ? " (0x" + hr.ToString("X8") + ")" : "") };
                }
            }
            catch (COMException ex)
            {
                return new InstallOutcome { Message = Explain(ex) };
            }
            catch (Exception ex)
            {
                return new InstallOutcome { Message = "Erreur : " + ex.Message };
            }
        }

        /// <summary>Masque une mise à jour de pilote : Windows Update ne la proposera ni ne l'installera plus.</summary>
        public bool Hide(DriverUpdateItem item)
        {
            try
            {
                dynamic u = item.WuUpdate;
                if (u == null) return false;
                u.IsHidden = true;
                return true;
            }
            catch { return false; }
        }

        public static string Explain(Exception ex)
        {
            var hr = (uint)(ex is COMException c ? c.ErrorCode : ex.HResult);
            switch (hr)
            {
                case 0x8024402C:
                case 0x80072EE7:
                case 0x80072EFD:
                    return "Pas de connexion aux serveurs Windows Update (0x" + hr.ToString("X8") + ")";
                case 0x80240016:
                    return "Une autre installation Windows Update est déjà en cours, réessaie dans quelques minutes";
                case 0x8024001E:
                    return "Le service Windows Update est arrêté ou en cours d'arrêt";
                case 0x80070422:
                    return "Le service Windows Update est désactivé sur ce PC";
                case 0x8024A000:
                    return "Windows Update est occupé (mises à jour automatiques en cours)";
                default:
                    return "Erreur Windows Update 0x" + hr.ToString("X8") + " : " + ex.Message;
            }
        }

        static T Try<T>(Func<T> f, T fallback)
        {
            try { return f(); } catch { return fallback; }
        }
    }
}
