using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using Microsoft.Win32;
using RsolvePilotes.Infra;
using RsolvePilotes.Models;

namespace RsolvePilotes.Services
{
    /// <summary>Points de restauration, sauvegarde et restauration des pilotes.</summary>
    public static class BackupService
    {
        public static string Root => AppPaths.DataDir("Sauvegardes");

        const string RestoreKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";

        /// <summary>
        /// Crée un point de restauration. type : 10 = installation de pilote, 0 = installation d'application,
        /// 12 = modification des réglages.
        /// </summary>
        public static OperationResult CreateRestorePoint(string description, int type = 10)
        {
            // Windows limite à un point de restauration par 24 h : on lève la limite le temps de l'appel,
            // puis on remet le réglage d'origine (on ne change pas durablement la configuration du client)
            object previous = null;
            bool changed = false;
            try
            {
                using (var key = Registry.LocalMachine.CreateSubKey(RestoreKey))
                {
                    previous = key?.GetValue("SystemRestorePointCreationFrequency");
                    key?.SetValue("SystemRestorePointCreationFrequency", 0, RegistryValueKind.DWord);
                    changed = key != null;
                }
            }
            catch { }

            try
            {
                using (var mc = new ManagementClass(@"\\.\root\default", "SystemRestore", null))
                {
                    // 100 = début de modification système
                    var result = mc.InvokeMethod("CreateRestorePoint", new object[] { description, type, 100 });
                    var code = Convert.ToUInt32(result);
                    if (code == 0) return OperationResult.Success("Point de restauration créé");
                    if (code == 1058) return OperationResult.Fail("La protection du système est désactivée sur ce PC");
                    return OperationResult.Fail("Point de restauration refusé par Windows (code " + code + ")");
                }
            }
            catch (Exception ex)
            {
                return OperationResult.Fail("Point de restauration impossible : " + ex.Message);
            }
            finally
            {
                if (changed)
                {
                    try
                    {
                        using (var key = Registry.LocalMachine.OpenSubKey(RestoreKey, true))
                        {
                            if (previous is int v) key?.SetValue("SystemRestorePointCreationFrequency", v, RegistryValueKind.DWord);
                            else key?.DeleteValue("SystemRestorePointCreationFrequency", false);
                        }
                    }
                    catch { }
                }
            }
        }

        /// <summary>Active la protection du système (points de restauration) sur le disque de Windows.</summary>
        public static OperationResult EnableSystemProtection()
        {
            try
            {
                var drive = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\";
                using (var mc = new ManagementClass(@"\\.\root\default", "SystemRestore", null))
                {
                    var code = Convert.ToUInt32(mc.InvokeMethod("Enable", new object[] { drive }));
                    return code == 0
                        ? OperationResult.Success("Protection du système activée sur " + drive)
                        : OperationResult.Fail("Activation refusée par Windows (code " + code + ")");
                }
            }
            catch (Exception ex)
            {
                return OperationResult.Fail("Activation impossible : " + ex.Message);
            }
        }

        /// <summary>Date du dernier point de restauration, null s'il n'y en a aucun (ou si la lecture échoue).</summary>
        public static DateTime? LastRestorePoint()
        {
            try
            {
                DateTime? last = null;
                using (var s = new ManagementObjectSearcher(@"root\default", "SELECT CreationTime FROM SystemRestore"))
                    foreach (var o in s.Get())
                    {
                        var t = o["CreationTime"] as string;
                        if (string.IsNullOrEmpty(t)) continue;
                        var d = ManagementDateTimeConverter.ToDateTime(t);
                        if (last == null || d > last) last = d;
                    }
                return last;
            }
            catch { return null; }
        }

        static string NewFolder(string label)
        {
            var name = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + "_" + AppPaths.SafeFileName(Environment.MachineName)
                       + (string.IsNullOrEmpty(label) ? "" : "_" + AppPaths.SafeFileName(label));
            var dir = Path.Combine(Root, name);
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// <summary>Sauvegarde ciblée : uniquement les paquets oemXX.inf qui vont être remplacés.</summary>
        public static OperationResult ExportInfs(IEnumerable<string> oemInfs, string label)
        {
            // Uniquement des noms de paquets tiers valides (oemNN.inf), passés tels quels à pnputil
            var infs = oemInfs.Where(i => !string.IsNullOrEmpty(i) && System.Text.RegularExpressions.Regex.IsMatch(i, @"^oem\d+\.inf$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (infs.Count == 0) return OperationResult.Success("Rien à sauvegarder (pilotes d'origine Windows)");
            if (!OsInfo.HasModernPnputil)
                return OperationResult.Fail("Sauvegarde ciblée disponible à partir de Windows 10 (le point de restauration reste actif)");

            var dir = NewFolder(label);
            int ok = 0;
            foreach (var inf in infs)
            {
                var sub = Path.Combine(dir, Path.GetFileNameWithoutExtension(inf));
                Directory.CreateDirectory(sub);
                var r = Proc.Run(OsInfo.SystemTool("pnputil.exe"), "/export-driver " + inf + " \"" + sub + "\"", 300000);
                if (r.ExitCode == 0) ok++;
            }
            CleanEmpty(dir);
            return ok > 0
                ? OperationResult.Success(ok + " pilote(s) sauvegardé(s)", dir)
                : OperationResult.Fail("La sauvegarde des pilotes a échoué");
        }

        /// <summary>Sauvegarde de tous les pilotes tiers (peut peser plusieurs Go avec les pilotes GPU).</summary>
        public static OperationResult ExportAll()
        {
            if (!OsInfo.IsWin81OrLater)
                return OperationResult.Fail("Sauvegarde complète disponible à partir de Windows 8.1");
            return ExportAllTo(NewFolder("complet"));
        }

        /// <summary>Sauvegarde de tous les pilotes tiers dans un dossier choisi (ex. sur le disque de sauvegarde du client).</summary>
        public static OperationResult ExportAllTo(string dir)
        {
            if (!OsInfo.IsWin81OrLater)
                return OperationResult.Fail("Sauvegarde complète disponible à partir de Windows 8.1");
            Directory.CreateDirectory(dir);
            ProcessResult r = OsInfo.HasModernPnputil
                ? Proc.Run(OsInfo.SystemTool("pnputil.exe"), "/export-driver * \"" + dir + "\"", 1800000)
                : Proc.Run(OsInfo.SystemTool("dism.exe"), "/online /export-driver /destination:\"" + dir + "\"", 1800000);

            if (r.TimedOut) return OperationResult.Fail("Sauvegarde trop longue, interrompue");
            var count = SafeCountInf(dir);
            if (count == 0)
            {
                CleanEmpty(dir);
                return OperationResult.Fail("Aucun pilote exporté (code " + r.ExitCode + ")");
            }
            return OperationResult.Success(count + " pilote(s) sauvegardé(s)", dir);
        }

        public static List<BackupEntry> List()
        {
            var list = new List<BackupEntry>();
            try
            {
                foreach (var dir in Directory.GetDirectories(Root))
                {
                    var info = new DirectoryInfo(dir);
                    long size = 0;
                    try { size = info.GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); } catch { }
                    list.Add(new BackupEntry
                    {
                        Name = info.Name,
                        Path = dir,
                        Date = info.CreationTime,
                        InfCount = SafeCountInf(dir),
                        SizeBytes = size,
                    });
                }
            }
            catch { }
            return list.OrderByDescending(b => b.Date).ToList();
        }

        public static OperationResult Restore(string dir)
        {
            if (!Directory.Exists(dir)) return OperationResult.Fail("Dossier introuvable");
            var pnputil = OsInfo.SystemTool("pnputil.exe");

            if (OsInfo.HasModernPnputil)
            {
                var r = Proc.Run(pnputil, "/add-driver \"" + Path.Combine(dir, "*.inf") + "\" /subdirs /install", 1800000);
                // 0 = OK, 3010 = OK avec redémarrage
                return r.ExitCode == 0 || r.ExitCode == 3010
                    ? OperationResult.Success("Pilotes restaurés" + (r.ExitCode == 3010 ? " (redémarrage requis)" : ""))
                    : OperationResult.Fail("Restauration partielle ou en échec (code " + r.ExitCode + ")");
            }

            // Windows 7 / 8 : ancienne syntaxe, un fichier à la fois
            int ok = 0, total = 0;
            foreach (var inf in Directory.GetFiles(dir, "*.inf", SearchOption.AllDirectories))
            {
                total++;
                var r = Proc.Run(pnputil, "-i -a \"" + inf + "\"", 600000);
                if (r.ExitCode == 0) ok++;
            }
            return ok > 0
                ? OperationResult.Success(ok + "/" + total + " pilote(s) restauré(s)")
                : OperationResult.Fail("Aucun pilote restauré");
        }

        public static OperationResult Delete(string dir)
        {
            try
            {
                // Sécurité : on ne supprime que dans le dossier Sauvegardes de l'appli
                var full = Path.GetFullPath(dir).TrimEnd('\\');
                var root = Path.GetFullPath(Root).TrimEnd('\\') + "\\";
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || full.Length <= root.Length)
                    return OperationResult.Fail("Dossier hors des sauvegardes Rsolve");
                Directory.Delete(full, true);
                return OperationResult.Success("Sauvegarde supprimée");
            }
            catch (Exception ex)
            {
                return OperationResult.Fail("Suppression impossible : " + ex.Message);
            }
        }

        static int SafeCountInf(string dir)
        {
            try { return Directory.GetFiles(dir, "*.inf", SearchOption.AllDirectories).Length; }
            catch { return 0; }
        }

        static void CleanEmpty(string dir)
        {
            try
            {
                foreach (var sub in Directory.GetDirectories(dir))
                    if (!Directory.EnumerateFileSystemEntries(sub).Any()) Directory.Delete(sub);
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
            catch { }
        }
    }
}
