using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RsolvePilotes.Infra;
using RsolvePilotes.Models;
using RsolvePilotes.Services;

namespace RsolvePilotes
{
    /// <summary>
    /// Liste des versions d'un pilote dans le Catalogue Microsoft, pour revenir à une version précise
    /// (ex. pilote récent qui pose problème après une mise à jour de Windows).
    /// </summary>
    public class VersionsWindow : Window
    {
        readonly InstalledDriver _driver;
        readonly Engine _engine;
        readonly StackPanel _list = new StackPanel();
        readonly TextBlock _status = new TextBlock();

        public bool Changed { get; private set; }
        public bool RebootRequired { get; private set; }

        public VersionsWindow(InstalledDriver driver, Engine engine)
        {
            _driver = driver;
            _engine = engine;

            DarkTitle.Apply(this);
            Title = "Versions de " + driver.DeviceName;
            Width = 640;
            Height = 560;
            MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = Brush("BgBrush");
            Foreground = Brush("TextBrush");
            FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
            FontSize = 13;

            var root = new DockPanel { Margin = new Thickness(20) };

            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            header.Children.Add(new TextBlock { Text = driver.DeviceName, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            header.Children.Add(new TextBlock { Text = "Installé : " + driver.Version + (driver.Date.HasValue ? " du " + Format.Date(driver.Date) : ""), Margin = new Thickness(0, 4, 0, 0) });
            header.Children.Add(new TextBlock
            {
                Text = "Versions publiées dans le Catalogue Microsoft pour ce Windows. Choisir une version retire le pilote actuel (sauvegardé avant) puis installe celle-ci.",
                Style = (Style)Application.Current.FindResource("Muted"),
                Margin = new Thickness(0, 6, 0, 0),
            });
            _status.Margin = new Thickness(0, 10, 0, 0);
            _status.Foreground = Brush("AccentBrush");
            _status.TextWrapping = TextWrapping.Wrap;
            _status.Text = "Recherche des versions…";
            header.Children.Add(_status);
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list };
            root.Children.Add(scroll);
            Content = root;

            Loaded += async (s, e) => await LoadAsync();
        }

        static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);

        async Task LoadAsync()
        {
            List<CatalogVersion> versions;
            try
            {
                versions = await Task.Run(() => CatalogService.ListVersions(_driver.HardwareId));
            }
            catch (Exception ex)
            {
                _status.Text = "Recherche impossible : " + ex.Message;
                return;
            }

            if (versions.Count == 0)
            {
                _status.Text = "Aucune version trouvée dans le Catalogue Microsoft pour ce périphérique.";
                return;
            }

            _status.Text = versions.Count + " version(s) trouvée(s)";
            var installed = Versions.Parse(_driver.Version);

            foreach (var v in versions)
            {
                var card = new Border
                {
                    Style = (Style)Application.Current.FindResource("Card"),
                    Padding = new Thickness(14, 10, 14, 10),
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var info = new StackPanel();
                info.Children.Add(new TextBlock { Text = v.Version, FontWeight = FontWeights.SemiBold, FontSize = 14 });
                var sub = "Publiée le " + Format.Date(v.Date) + (v.SizeBytes > 0 ? " · " + Format.Size(v.SizeBytes) : "");
                info.Children.Add(new TextBlock { Text = sub, Style = (Style)Application.Current.FindResource("Muted") });
                grid.Children.Add(info);

                var vv = Versions.Parse(v.Version);
                bool isCurrent = vv != null && installed != null && vv == installed;
                UIElement right;
                if (isCurrent)
                {
                    right = new TextBlock { Text = "Installée", Foreground = Brush("SuccessBrush"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                }
                else
                {
                    var older = vv != null && installed != null && vv < installed;
                    var btn = new Button
                    {
                        Content = older ? "Revenir à cette version" : "Installer cette version",
                        Style = (Style)Application.Current.FindResource("SecondaryButton"),
                        Tag = v,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    btn.Click += async (s, e) => await InstallAsync((CatalogVersion)((Button)s).Tag);
                    right = btn;
                }
                Grid.SetColumn(right, 1);
                grid.Children.Add(right);
                card.Child = grid;
                _list.Children.Add(card);
            }
        }

        async Task InstallAsync(CatalogVersion v)
        {
            var msg = "Installer la version " + v.Version + " pour " + _driver.DeviceName + " ?\n\n" +
                      "Le pilote actuel (" + _driver.Version + ") est sauvegardé puis retiré, et un point de restauration est créé.";
            if (_driver.RawClass.Equals("NET", StringComparison.OrdinalIgnoreCase))
                msg += "\n\nC'est une carte réseau : la connexion peut couper quelques secondes.";
            if (DarkMessageBox.Show(this, msg, "Rsolve Pilotes", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            IsEnabled = false;
            try
            {
                _status.Text = "Création du point de restauration…";
                await Task.Run(() => BackupService.CreateRestorePoint("Rsolve Pilotes - avant changement de version"));
                var outcome = await Task.Run(() => _engine.InstallVersion(_driver, v, st => Dispatcher.Invoke(() => _status.Text = st)));
                _status.Text = outcome.Message;
                Changed = true;
                if (outcome.RebootRequired) RebootRequired = true;
                if (outcome.Success)
                    DarkMessageBox.Show(this, outcome.Message + (outcome.RebootRequired ? "\n\nRedémarre le PC pour finir." : ""), "Rsolve Pilotes",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                else
                    DarkMessageBox.Show(this, outcome.Message + "\n\nTu peux remettre l'ancien pilote depuis l'onglet Sauvegardes.", "Rsolve Pilotes",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                _status.Text = "Installation interrompue : " + ex.Message;
            }
            finally
            {
                IsEnabled = true;
            }
        }

        /// <summary>Pas de fermeture au milieu d'un changement de pilote : le matériel resterait sans pilote.</summary>
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            if (!IsEnabled) e.Cancel = true;
        }
    }
}
