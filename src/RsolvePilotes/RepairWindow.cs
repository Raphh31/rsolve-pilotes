using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RsolvePilotes.Infra;
using RsolvePilotes.Services;

namespace RsolvePilotes
{
    /// <summary>
    /// « Un périphérique a disparu ? » : plus de son, plus de Wi-Fi, Bluetooth absent après une mise à jour.
    /// Diagnostic en clair, réparation en un clic, retour au pilote d'avant encore présent sur le PC.
    /// </summary>
    public class RepairWindow : Window
    {
        static readonly DeviceKind[] Kinds = { DeviceKind.Son, DeviceKind.Reseau, DeviceKind.Bluetooth, DeviceKind.Affichage, DeviceKind.Camera, DeviceKind.Saisie, DeviceKind.Tout };

        readonly Dictionary<DeviceKind, Button> _choices = new Dictionary<DeviceKind, Button>();
        readonly TextBlock _headline = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        readonly StackPanel _findings = new StackPanel();
        readonly StackPanel _devices = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        readonly CheckBox _enable = new CheckBox { Content = "Réactiver les périphériques désactivés", IsChecked = true, Margin = new Thickness(0, 4, 0, 0) };
        readonly CheckBox _online = new CheckBox { Content = "Chercher un pilote sur internet s'il n'y en a aucun sur le PC", IsChecked = true, Margin = new Thickness(0, 4, 0, 0) };
        readonly CheckBox _rollback = new CheckBox { Content = "Remettre le pilote d'avant si ça ne suffit pas", IsChecked = true, Margin = new Thickness(0, 4, 0, 0) };
        readonly Button _repair = new Button { Content = "Réparer", Padding = new Thickness(22, 9, 22, 9) };
        readonly Button _devmgmt = new Button { Content = "Gestionnaire de périphériques", Margin = new Thickness(8, 0, 0, 0) };
        readonly TextBox _log = new TextBox
        {
            IsReadOnly = true, Height = 150, Margin = new Thickness(0, 10, 0, 0), FontFamily = new FontFamily("Consolas"), FontSize = 12,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
        };
        readonly TextBlock _more = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        DeviceKind _kind;
        bool _busy, _repairing;

        public bool Changed { get; private set; }

        public RepairWindow(DeviceKind kind = DeviceKind.Son)
        {
            _kind = kind;
            DarkTitle.Apply(this);
            Title = "Un périphérique a disparu ?";
            Width = 760;
            Height = 720;
            MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = Brush("BgBrush");
            Foreground = Brush("TextBrush");
            FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
            FontSize = 13;

            var root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(new TextBlock { Text = "Périphérique disparu ou en panne", FontSize = 18, FontWeight = FontWeights.SemiBold });
            root.Children.Add(new TextBlock
            {
                Text = "Plus de son, plus de Wi-Fi, Bluetooth absent après une mise à jour ? Choisis ce qui ne marche plus : Rsolve cherche le matériel, explique ce qui cloche, "
                       + "puis répare dans l'ordre (services, réactivation, nouvelle détection, réinstallation, pilote manquant, pilote d'avant). Un point de restauration est créé avant.",
                Style = St("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12),
            });

            var choices = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            foreach (var k in Kinds)
            {
                var kk = k;
                var b = new Button { Content = DeviceRules.Label(kk), Margin = new Thickness(0, 0, 8, 8), Style = St("SecondaryButton") };
                b.Click += async (s, e) => await ChooseAsync(kk);
                _choices[kk] = b;
                choices.Children.Add(b);
            }
            root.Children.Add(choices);

            var diag = Card();
            var diagPanel = new StackPanel();
            diagPanel.Children.Add(_headline);
            diagPanel.Children.Add(_findings);
            diagPanel.Children.Add(new TextBlock { Text = "Matériel concerné", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
            diagPanel.Children.Add(_devices);
            diag.Child = diagPanel;
            root.Children.Add(diag);

            var act = Card();
            var actPanel = new StackPanel();
            actPanel.Children.Add(new TextBlock { Text = "Réparation", FontWeight = FontWeights.SemiBold });
            actPanel.Children.Add(new TextBlock { Text = "Rien n'est supprimé : les pilotes restent sur le PC, et la réparation s'arrête dès que ça remarche.", Style = St("Muted"), TextWrapping = TextWrapping.Wrap });
            foreach (var cb in new[] { _enable, _online, _rollback }) { cb.Foreground = Brush("TextBrush"); actPanel.Children.Add(cb); }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            _repair.Style = St("PrimaryButton");
            _devmgmt.Style = St("SecondaryButton");
            buttons.Children.Add(_repair);
            buttons.Children.Add(_devmgmt);
            actPanel.Children.Add(buttons);
            _log.Background = Brush("Surface2Brush");
            _log.Foreground = Brush("TextBrush");
            _log.Visibility = Visibility.Collapsed;   // apparaît à la première ligne
            actPanel.Children.Add(_log);
            _more.Text = "Si ça ne suffit pas : 1. Redémarre le PC. 2. Windows Update > Options avancées > Mises à jour facultatives > Mises à jour de pilotes. "
                         + "3. Site d'assistance du fabricant du PC avec le modèle exact (pack audio, Intel Smart Sound, Wi-Fi). "
                         + "4. Matériel absent même dans le Gestionnaire de périphériques : vérifier qu'il n'est pas désactivé dans le BIOS.";
            _more.Foreground = Brush("WarningBrush");
            actPanel.Children.Add(_more);
            act.Child = actPanel;
            root.Children.Add(act);

            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };

            _repair.Click += async (s, e) => await RepairAsync();
            _devmgmt.Click += (s, e) => Proc.Open("devmgmt.msc");
            Loaded += async (s, e) => await ChooseAsync(_kind);
        }

        static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);
        static Style St(string key) => (Style)Application.Current.FindResource(key);

        static Border Card() => new Border { Style = St("Card"), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 10) };

        void Log(string s) => Dispatcher.BeginInvoke(new Action(() => { _log.Visibility = Visibility.Visible; _log.AppendText(s + Environment.NewLine); _log.ScrollToEnd(); }));

        void SetBusy(bool busy)
        {
            _busy = busy;
            _repair.IsEnabled = !busy;
            foreach (var b in _choices.Values) b.IsEnabled = !busy;
        }

        async Task ChooseAsync(DeviceKind kind)
        {
            if (_busy) return;
            _kind = kind;
            foreach (var kv in _choices) kv.Value.Style = St(kv.Key == kind ? "PrimaryButton" : "SecondaryButton");
            _log.Clear();
            _log.Visibility = Visibility.Collapsed;
            _more.Visibility = Visibility.Collapsed;
            await DiagnoseAsync();
        }

        async Task DiagnoseAsync()
        {
            SetBusy(true);
            _headline.Text = "Recherche du matériel…";
            _headline.Foreground = Brush("MutedBrush");
            _findings.Children.Clear();
            _devices.Children.Clear();
            var kind = _kind;
            try
            {
                var dg = await Task.Run(() => DeviceRepairService.Diagnose(kind));
                Show(dg);
            }
            catch (Exception ex) { _headline.Text = "Lecture impossible : " + ex.Message; }
            finally { SetBusy(false); }
        }

        void Show(DeviceDiagnosis dg)
        {
            _findings.Children.Clear();
            _devices.Children.Clear();
            _headline.Text = DeviceRules.Label(dg.Kind) + (dg.Ok ? " : tout fonctionne" : " : problème trouvé");
            _headline.Foreground = Brush(dg.Ok ? "SuccessBrush" : "WarningBrush");
            foreach (var f in dg.Findings)
                _findings.Children.Add(new TextBlock { Text = "• " + f, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) });

            var shown = dg.Devices.Where(d => dg.Kind != DeviceKind.Tout || !d.Working).ToList();
            if (shown.Count == 0)
                _devices.Children.Add(new TextBlock { Text = dg.Kind == DeviceKind.Tout ? "Aucun périphérique en panne ni disparu." : "Aucun périphérique de cette famille détecté.", Style = St("Muted") });
            foreach (var d in shown)
            {
                var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
                var head = new StackPanel { Orientation = Orientation.Horizontal };
                var state = d.Working ? "OK" : d.Missing ? "Disparu" : d.Problem == 22 ? "Désactivé" : "En panne";
                var color = d.Working ? "Success" : d.Missing || d.Problem == 28 ? "Danger" : "Warning";
                head.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(0, 0, 8, 0),
                    Background = Brush(color + "SoftBrush"),
                    Child = new TextBlock { Text = state, Foreground = Brush(color + "Brush"), FontSize = 12, FontWeight = FontWeights.SemiBold },
                });
                head.Children.Add(new TextBlock { Text = d.Name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(head);
                var info = d.StateText + (d.DriverText.Length > 0 ? " · pilote " + d.DriverText : "") + (d.UsesWindowsDriver ? " (pilote de Windows)" : "");
                panel.Children.Add(new TextBlock { Text = info, Style = St("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
                if (d.RsolveChange != null)
                    panel.Children.Add(new TextBlock { Text = "Rsolve a installé un pilote le " + d.RsolveChange.DateText + " (" + d.RsolveChange.VersionLine + ").", Style = St("Muted"), TextWrapping = TextWrapping.Wrap });
                if (d.Previous != null)
                {
                    var dev = d;
                    var back = new Button
                    {
                        Content = (d.UsesWindowsDriver ? "Remettre le pilote du fabricant " : "Remettre la version d'avant ") + d.Previous.Version,
                        Style = St("SecondaryButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0),
                    };
                    back.Click += async (s, e) => await RollBackAsync(dev);
                    panel.Children.Add(back);
                }
                _devices.Children.Add(panel);
            }
            _enable.Visibility = dg.Devices.Any(d => d.Present && d.Problem == 22) ? Visibility.Visible : Visibility.Collapsed;
        }

        async Task RepairAsync()
        {
            if (_busy) return;
            SetBusy(true);
            _repairing = true;
            _log.Clear();
            var kind = _kind;
            var opt = new RepairOptions
            {
                EnableDisabled = _enable.Visibility == Visibility.Visible && _enable.IsChecked == true,
                AllowOnline = _online.IsChecked == true,
                AllowRollback = _rollback.IsChecked == true,
            };
            DeviceDiagnosis after = null;
            try { after = await Task.Run(() => DeviceRepairService.Repair(kind, opt, Log)); }
            catch (Exception ex) { Log("Erreur : " + ex.Message); }
            finally { _repairing = false; SetBusy(false); }
            Changed = true;
            if (after != null)
            {
                Show(after);
                _more.Visibility = after.Ok ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        async Task RollBackAsync(DeviceState d)
        {
            if (_busy) return;
            if (DarkMessageBox.Show(this, "Remettre sur « " + d.Name + " » le pilote " + d.Previous.Text + " (encore présent sur le PC) ?\n\nUn point de restauration est créé avant.",
                    "Rsolve Pilotes", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            SetBusy(true);
            _repairing = true;
            _log.Clear();
            try
            {
                var err = await Task.Run(() =>
                {
                    Log(BackupService.CreateRestorePoint("Rsolve Pilotes - avant retour au pilote d'avant").Message);
                    var e = DeviceRepairService.RollBack(d, Log);
                    DeviceRepairService.Rescan();
                    return e;
                });
                Log(err == null ? "Fait." : "Pas fait : " + err);
                Changed = true;
            }
            catch (Exception ex) { Log("Erreur : " + ex.Message); }
            finally { _repairing = false; SetBusy(false); }
            await DiagnoseAsync();
        }

        /// <summary>Pas de fermeture au milieu d'une réparation : le matériel resterait sans pilote.</summary>
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            if (!_repairing) return;
            e.Cancel = true;
            Log("Réparation en cours : la fenêtre pourra être fermée à la fin.");
        }
    }
}
