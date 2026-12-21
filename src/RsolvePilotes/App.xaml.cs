using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using RsolvePilotes.Infra;

namespace RsolvePilotes
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            Http.Init();
            // Après une mise à jour : supprime l'ancienne version renommée
            RsolvePilotes.Services.UpdateService.CleanupAfterUpdate();
            DispatcherUnhandledException += OnUnhandled;
            base.OnStartup(e);

            if (Cli.IsCliMode(e.Args))
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var code = Cli.Run(e.Args);
                Shutdown(code);
                return;
            }

            var window = new RsolvePilotes.MainWindow();
            MainWindow = window;
            window.Show();

            var shots = Array.FindIndex(e.Args, a => a.TrimStart('/', '-').Equals("captures", StringComparison.OrdinalIgnoreCase));
            if (shots >= 0) _ = window.CaptureAsync(shots + 1 < e.Args.Length ? e.Args[shots + 1] : Path.Combine(AppPaths.DataDir("Config"), "captures"));
        }

        void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            try
            {
                var log = Path.Combine(AppPaths.DataDir("Config"), "erreurs.log");
                File.AppendAllText(log, DateTime.Now + "  " + e.Exception + Environment.NewLine + Environment.NewLine);
            }
            catch { }
            MessageBox.Show("Une erreur inattendue s'est produite :\n\n" + e.Exception.Message +
                            "\n\nLe détail est dans Config\\erreurs.log.", "Rsolve Pilotes",
                MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }
    }
}
