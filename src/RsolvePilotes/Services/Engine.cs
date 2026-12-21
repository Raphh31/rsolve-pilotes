using System;
using System.Collections.Generic;
using System.Linq;
using RsolvePilotes.Infra;
using RsolvePilotes.Models;

namespace RsolvePilotes.Services
{
    public class AnalysisResult
    {
        public SystemInfo Sys;
        public List<InstalledDriver> Installed = new List<InstalledDriver>();
        public List<DriverUpdateItem> Updates = new List<DriverUpdateItem>();
        public List<LinkCheckItem> Checks = new List<LinkCheckItem>();
        public int IgnoredCount;
        public int MissingCount;
        public string WuError;
    }

    /// <summary>
    /// Le moteur de l'appli : analyse et installation. Utilisé par la fenêtre et par la ligne de commande.
    /// </summary>
    public class Engine
    {
        readonly WindowsUpdateService _wu = new WindowsUpdateService();

        /// <param name="status">titre, détail</param>
        public AnalysisResult Analyse(Action<string, string> status, Action<string> log)
        {
            var r = new AnalysisResult();

            status("Lecture du matériel…", "");
            r.Sys = SystemInfoService.Get();

            status("Inventaire des pilotes installés…", "");
            r.Installed = InstalledDriverService.GetAll();
            log(r.Installed.Count + " pilotes installés trouvés");

            var updates = new List<DriverUpdateItem>();

            status("Recherche sur Windows Update…", "Ça peut prendre une à deux minutes, Windows interroge ses serveurs.");
            try
            {
                var found = _wu.Search(r.Installed);
                updates.AddRange(found);
                log(found.Count + " mise(s) à jour proposée(s) par Windows Update");
            }
            catch (Exception ex)
            {
                r.WuError = WindowsUpdateService.Explain(ex);
                log("Windows Update : " + r.WuError);
            }

            status("Recherche dans le Catalogue Microsoft…", "Versions plus récentes publiées par les fabricants (réseau, Wi-Fi, Bluetooth, audio…).");
            try
            {
                int added = 0;
                foreach (var c in CatalogService.Search(r.Installed, log))
                {
                    var key = Hw.Key(c.HardwareId);
                    var dup = updates.FirstOrDefault(u => !u.IsCatalog && key != null && key == Hw.Key(u.HardwareId));
                    // Pilote son : on garde celui que Windows Update propose pour ce PC précis
                    if (dup != null && c.IsSensitive) continue;
                    if (dup != null)
                    {
                        var vDup = Versions.Parse(dup.NewVersion);
                        var vCat = Versions.Parse(c.NewVersion);
                        if (vDup == null || vCat == null || vDup >= vCat) continue;
                        dup.IsSelected = false;
                        dup.Status = "Version plus récente trouvée dans le Catalogue Microsoft";
                    }
                    updates.Add(c);
                    added++;
                }
                log(added + " mise(s) à jour trouvée(s) dans le Catalogue Microsoft");
            }
            catch (Exception ex)
            {
                log("Catalogue Microsoft : " + ex.Message);
            }

            status("Recherche des périphériques sans pilote…", "");
            try
            {
                var missing = MissingDeviceService.GetMissing();
                r.MissingCount = missing.Count;
                if (missing.Count > 0) log(missing.Count + " périphérique(s) sans pilote ou en erreur");
                foreach (var dev in missing)
                {
                    var keys = dev.HardwareIds.Select(Hw.Key).Where(k => k != null).Distinct().ToList();
                    // Déjà proposé par Windows Update ? Le matériel n'a pas de pilote : il lui en faut un
                    var offered = updates.Where(u => keys.Contains(Hw.Key(u.HardwareId) ?? "")).ToList();
                    if (offered.Count > 0)
                    {
                        foreach (var u in offered.Where(u => !u.IsCatalog))
                        {
                            u.IsMissingDriver = true;
                            u.DeviceId = dev.DeviceId;
                            if (u.IsSensitive && DeviceRules.UpdateCaution(u.DriverClass, new[] { u.HardwareId }, u.Model + " " + u.Title, false, u.IsOptional) == null)
                            {
                                u.IsSensitive = false;
                                u.IsSelected = !u.IsOlderThanInstalled;
                                u.Status = dev.ErrorText;
                            }
                        }
                        continue;
                    }

                    DriverUpdateItem item = null;
                    try { item = CatalogService.FindForMissing(dev); }
                    catch (Exception ex) { log("Catalogue (" + dev.Name + ") : " + ex.Message); }

                    if (item != null)
                    {
                        updates.Add(item);
                        log("Pilote trouvé pour " + dev.Name + " : " + item.NewVersion);
                    }
                    else
                    {
                        var id = dev.HardwareIds.FirstOrDefault() ?? dev.DeviceId;
                        r.Checks.Add(new LinkCheckItem
                        {
                            Category = "Périphérique sans pilote",
                            Name = dev.Name,
                            Installed = id,
                            Status = CheckStatus.Warning,
                            Note = dev.ErrorText + ". Aucun pilote trouvé chez Microsoft : cherche avec l'identifiant matériel.",
                            Url = "https://www.google.com/search?q=" + Uri.EscapeDataString((keys.FirstOrDefault() ?? id) + " driver"),
                            UrlLabel = "Chercher le pilote",
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                log("Périphériques sans pilote : " + ex.Message);
            }

            var isIgnored = IgnoreService.Matcher();
            foreach (var u in updates)
            {
                if (isIgnored(u)) r.IgnoredCount++;
                else r.Updates.Add(u);
            }
            if (r.IgnoredCount > 0) log(r.IgnoredCount + " pilote(s) ignoré(s) à ta demande");

            r.Updates = r.Updates
                .OrderByDescending(u => u.IsMissingDriver)
                .ThenBy(u => !u.IsSafeForAuto)
                .ThenBy(u => u.DriverClass)
                .ToList();

            status("Vérification carte graphique et carte mère…", "");
            try { r.Checks.InsertRange(0, HardwareCheckService.CheckAll(r.Sys, log)); }
            catch (Exception ex) { log("Vérification matériel : " + ex.Message); }

            return r;
        }

        public InstallOutcome Install(DriverUpdateItem item, Action<string> onStatus)
        {
            // État du périphérique avant : s'il marche moins bien après, le pilote d'avant est remis tout de suite
            var before = DriverGuard.Take(item.DeviceId);
            var outcome = item.IsCatalog ? CatalogService.Install(item, onStatus) : _wu.Install(item, onStatus);
            if (outcome.Success)
            {
                var problem = DriverGuard.Verify(before, outcome.RebootRequired, onStatus);
                if (problem != null)
                {
                    outcome.Success = false;
                    outcome.Message = problem;
                    // Windows Update ne doit pas le réinstaller dans le dos du client
                    if (!item.IsCatalog && _wu.Hide(item)) outcome.Message += " · masqué dans Windows Update";
                }
            }
            HistoryService.Append(new HistoryEntry
            {
                Date = DateTime.Now,
                Computer = Environment.MachineName,
                Device = item.DisplayName,
                OldVersion = item.InstalledVersion,
                NewVersion = item.NewVersion,
                Source = item.Source,
                Result = outcome.Message,
                Success = outcome.Success,
            });
            return outcome;
        }

        public InstallOutcome InstallVersion(InstalledDriver current, CatalogVersion target, Action<string> onStatus)
        {
            var outcome = CatalogService.InstallSpecificVersion(current, target, onStatus);
            HistoryService.Append(new HistoryEntry
            {
                Date = DateTime.Now,
                Computer = Environment.MachineName,
                Device = current.DeviceName,
                OldVersion = current.Version,
                NewVersion = target.Version,
                Source = "Catalogue Microsoft (version choisie)",
                Result = outcome.Message,
                Success = outcome.Success,
            });
            return outcome;
        }

        /// <summary>Point de restauration + sauvegarde des pilotes remplacés, avant une série d'installations.</summary>
        public void PrepareSafety(IEnumerable<DriverUpdateItem> items, Action<string, string> status, Action<string> log, out OperationResult restorePoint)
        {
            status("Création du point de restauration…", "");
            restorePoint = BackupService.CreateRestorePoint("Rsolve Pilotes - avant mise à jour des pilotes");
            log(restorePoint.Message);

            status("Sauvegarde des pilotes actuels…", "");
            var bk = BackupService.ExportInfs(items.Select(u => u.InstalledInf), "avant-maj");
            log(bk.Message);
        }
    }
}
