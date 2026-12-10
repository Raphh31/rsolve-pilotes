using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using RsolvePilotes.Infra;
using RsolvePilotes.Services;

namespace RsolvePilotes
{
    /// <summary>
    /// Mode ligne de commande, sans fenêtre :
    ///   RsolvePilotes.exe /analyse      analyse + rapport, rien n'est installé
    ///   RsolvePilotes.exe /auto         analyse + installation des pilotes sûrs + rapport
    ///   RsolvePilotes.exe /rapport      rapport du PC seulement
    ///   ajouter /redemarrer pour redémarrer à la fin si un pilote le demande
    /// Codes de sortie : 0 = OK, 1 = erreur, 3010 = redémarrage nécessaire.
    /// Depuis un script : start /wait RsolvePilotes.exe /auto
    /// </summary>
    public static class Cli
    {
        public static bool IsCliMode(string[] args)
            => args.Any(a => Is(a, "analyse") || Is(a, "auto") || Is(a, "rapport") || Is(a, "aide") || Is(a, "?"));

        static bool Is(string arg, string name)
        {
            var a = arg.TrimStart('/', '-').ToLowerInvariant();
            return a == name;
        }

        public static int Run(string[] args)
        {
            if (args.Any(a => Is(a, "aide") || Is(a, "?")))
            {
                MessageBox.Show(
                    "RsolvePilotes.exe /analyse : analyse et rapport, sans rien installer\n" +
                    "RsolvePilotes.exe /auto : installe les pilotes sûrs puis fait le rapport\n" +
                    "RsolvePilotes.exe /rapport : rapport du PC seulement\n" +
                    "Ajoute /redemarrer pour redémarrer à la fin si nécessaire.\n\n" +
                    "Depuis un script : start /wait RsolvePilotes.exe /auto\n" +
                    "Codes de sortie : 0 OK, 1 erreur, 3010 redémarrage nécessaire.\n" +
                    "Le journal et le rapport sont dans le dossier Rapports.",
                    "Rsolve Pilotes : ligne de commande", MessageBoxButton.OK, MessageBoxImage.Information);
                return 0;
            }

            var logFile = Path.Combine(AppPaths.DataDir("Rapports"),
                "Journal_" + AppPaths.SafeFileName(Environment.MachineName) + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm") + ".txt");
            var sb = new StringBuilder();
            Action<string> log = line =>
            {
                lock (sb) sb.AppendLine(DateTime.Now.ToString("HH:mm:ss") + "  " + line);
                try { File.WriteAllText(logFile, sb.ToString(), new UTF8Encoding(true)); } catch { }
            };
            Action<string, string> status = (t, d) => log(t + (string.IsNullOrEmpty(d) ? "" : " - " + d));

            int exit = 0;
            try
            {
                log("Rsolve Pilotes " + UpdateService.Current.ToString(3) + " - ligne de commande : " + string.Join(" ", args));
                var engine = new Engine();

                if (args.Any(a => Is(a, "rapport")) && !args.Any(a => Is(a, "analyse") || Is(a, "auto")))
                {
                    var sys = SystemInfoService.Get();
                    var drivers = InstalledDriverService.GetAll();
                    var rep = ReportService.Export(sys, drivers, null, null);
                    log(rep.Message + (rep.Ok ? " : " + rep.Path : ""));
                    return rep.Ok ? 0 : 1;
                }

                var r = engine.Analyse(status, log);
                bool reboot = false;

                if (args.Any(a => Is(a, "auto")))
                {
                    var todo = r.Updates.Where(u => u.IsSelected && u.IsSafeForAuto).ToList();
                    log(todo.Count + " pilote(s) à installer");
                    if (todo.Count > 0)
                    {
                        engine.PrepareSafety(todo, status, log, out _);
                        int fail = 0;
                        foreach (var u in todo)
                        {
                            var o = engine.Install(u, s => { });
                            u.Status = o.Message;
                            log(u.DisplayName + " : " + o.Message);
                            if (!o.Success) fail++;
                            if (o.RebootRequired) reboot = true;
                        }
                        if (fail > 0) exit = 1;
                    }
                }

                var report = ReportService.Export(r.Sys, r.Installed, r.Updates, r.Checks);
                log(report.Message + (report.Ok ? " : " + report.Path : ""));

                if (reboot)
                {
                    exit = exit == 0 ? 3010 : exit;
                    if (args.Any(a => Is(a, "redemarrer")))
                    {
                        log("Redémarrage dans 30 secondes");
                        Proc.Open(OsInfo.SystemTool("shutdown.exe"), "/r /t 30 /c \"Rsolve Pilotes : redémarrage pour finir l'installation des pilotes\"");
                    }
                }
            }
            catch (Exception ex)
            {
                log("Erreur : " + ex);
                exit = 1;
            }
            log("Fin, code " + exit);
            return exit;
        }
    }
}
