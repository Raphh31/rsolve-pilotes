using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using RsolvePilotes.Infra;
using RsolvePilotes.Models;
using RsolvePilotes.Services;

namespace RsolvePilotes
{
    public partial class MainWindow : Window, INotifyPropertyChanged
    {
        readonly Engine _engine = new Engine();
        readonly Dictionary<string, string> _settings;
        readonly StringBuilder _log = new StringBuilder();

        SystemInfo _sys;
        List<InstalledDriver> _installedList = new List<InstalledDriver>();
        readonly ObservableCollection<InstalledDriver> _installed = new ObservableCollection<InstalledDriver>();
        UpdateInfo _update;

        public ObservableCollection<DriverUpdateItem> Updates { get; } = new ObservableCollection<DriverUpdateItem>();
        public ObservableCollection<LinkCheckItem> Checks { get; } = new ObservableCollection<LinkCheckItem>();
        public ObservableCollection<BackupEntry> Backups { get; } = new ObservableCollection<BackupEntry>();
        public ObservableCollection<InfoSection> InfoSections { get; } = new ObservableCollection<InfoSection>();
        public ObservableCollection<HistoryEntry> History { get; } = new ObservableCollection<HistoryEntry>();
        public ICollectionView InstalledView { get; }

        public MainWindow()
        {
            InitializeComponent();
            DarkTitle.Apply(this);
            _settings = Settings.Load();
            _isAutoMode = _settings.TryGetValue("mode", out var mode) && mode == "auto";
            _hideInbox = !_settings.TryGetValue("masquer_windows", out var hide) || hide != "non";

            InstalledView = CollectionViewSource.GetDefaultView(_installed);
            InstalledView.Filter = FilterInstalled;

            DataContext = this;
            Loaded += async (s, e) => await LoadInitialAsync();
        }

        // ================= Propriétés affichées =================

        public event PropertyChangedEventHandler PropertyChanged;
        void Notify([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            set { _isBusy = value; Notify(); Notify(nameof(IsNotBusy)); Notify(nameof(CanInstall)); }
        }
        public bool IsNotBusy => !_isBusy;

        string _statusText = "Prêt";
        public string StatusText { get => _statusText; set { _statusText = value; Notify(); } }

        string _statusDetail = "Clique sur « Analyser le PC » pour rechercher les pilotes à mettre à jour.";
        public string StatusDetail { get => _statusDetail; set { _statusDetail = value; Notify(); } }

        bool _isAutoMode;
        public bool IsAutoMode
        {
            get => _isAutoMode;
            set
            {
                if (_isAutoMode == value) return;
                _isAutoMode = value;
                _settings["mode"] = value ? "auto" : "manuel";
                Settings.Save(_settings);
                Notify(); Notify(nameof(IsManualMode));
                if (!IsBusy)
                    StatusDetail = value
                        ? "Mode Auto : après l'analyse, les pilotes sûrs s'installent seuls (point de restauration créé avant)."
                        : "Mode Manuel : tu choisis les pilotes à installer.";
            }
        }
        public bool IsManualMode
        {
            get => !_isAutoMode;
            set { if (value) IsAutoMode = false; }
        }

        bool _hideInbox;
        public bool HideInbox
        {
            get => _hideInbox;
            set
            {
                _hideInbox = value;
                _settings["masquer_windows"] = value ? "oui" : "non";
                Settings.Save(_settings);
                Notify();
                RefreshInstalledView();
            }
        }

        bool _rebootRequired;
        public bool RebootRequired { get => _rebootRequired; set { _rebootRequired = value; Notify(); } }

        bool _analysed;
        public int UpdatesCount => Updates.Count;
        public bool UpdatesEmpty => Updates.Count == 0;
        public string UpdatesEmptyText => _analysed
            ? "Aucune mise à jour de pilote trouvée. Tout est à jour de ce côté."
            : "Lance une analyse pour voir les mises à jour disponibles.";
        public bool ChecksEmpty => Checks.Count == 0;
        public bool AllSelected => Updates.Count > 0 && Updates.Where(u => !u.IsDone && u.IsSafeForAuto).All(u => u.IsSelected);
        public string SelectAllLabel => AllSelected ? "Tout décocher" : "Tout cocher";
        public bool CanInstall => !_isBusy && Updates.Any(u => u.IsSelected && !u.IsDone);

        int _ignoredCount;
        public int IgnoredCount { get => _ignoredCount; set { _ignoredCount = value; Notify(); Notify(nameof(HasIgnored)); Notify(nameof(IgnoredLabel)); } }
        public bool HasIgnored => _ignoredCount > 0;
        public string IgnoredLabel => "Réafficher les ignorés (" + _ignoredCount + ")";

        int _installedCount;
        public int InstalledCount { get => _installedCount; set { _installedCount = value; Notify(); } }

        string _backupStatus = "";
        public string BackupStatus { get => _backupStatus; set { _backupStatus = value; Notify(); } }
        public bool BackupsEmpty => Backups.Count == 0;
        public bool HistoryEmpty => History.Count == 0;

        public bool UpdateAvailable => _update != null;
        public string UpdateLabel => _update == null ? "" : "Nouvelle version " + _update.Version.ToString(3) + " disponible";

        public string LogText => _log.ToString();

        public string OsLine => _sys == null ? "" : _sys.OsName;
        public string AppVersion => "Version " + UpdateService.Current.ToString(3);

        void NotifyLists()
        {
            Notify(nameof(UpdatesCount)); Notify(nameof(UpdatesEmpty)); Notify(nameof(UpdatesEmptyText));
            Notify(nameof(ChecksEmpty)); Notify(nameof(AllSelected)); Notify(nameof(SelectAllLabel)); Notify(nameof(CanInstall));
        }

        void Log(string line)
        {
            Dispatcher.Invoke(() =>
            {
                _log.AppendLine(DateTime.Now.ToString("HH:mm:ss") + "  " + line);
                Notify(nameof(LogText));
                LogBox?.ScrollToEnd();
            });
        }

        void SetStatus(string text, string detail = null)
        {
            Dispatcher.Invoke(() =>
            {
                StatusText = text;
                if (detail != null) StatusDetail = detail;
            });
            Log(text + (string.IsNullOrEmpty(detail) ? "" : " - " + detail));
        }

        // ================= Chargement =================

        async Task LoadInitialAsync()
        {
            try
            {
                _sys = await Task.Run(() => SystemInfoService.Get());
                FillInfo();
                Log("Système : " + _sys.OsName + " " + _sys.OsVersion + " · " + _sys.Cpu);
            }
            catch (Exception ex) { Log("Lecture du matériel impossible : " + ex.Message); }
            RefreshBackups();
            RefreshHistory();
            IgnoredCount = IgnoreService.Count;
            // Pilotes installés visibles tout de suite, sans attendre une analyse
            try
            {
                var installed = await Task.Run(() => InstalledDriverService.GetAll());
                if (_installedList.Count == 0) SetInstalled(installed);
            }
            catch (Exception ex) { Log("Lecture des pilotes installés impossible : " + ex.Message); }

            _update = await Task.Run(() => UpdateService.Check());
            Notify(nameof(UpdateAvailable)); Notify(nameof(UpdateLabel));
            if (_update != null) Log("Nouvelle version de l'appli disponible : " + _update.Tag);
        }

        void FillInfo()
        {
            InfoSections.Clear();
            foreach (var s in SystemInfoService.ToSections(_sys)) InfoSections.Add(s);
            Notify(nameof(OsLine));
        }

        // ================= Analyse =================

        async void Analyse_Click(object sender, RoutedEventArgs e) => await AnalyseAsync();

        async Task AnalyseAsync()
        {
            IsBusy = true;
            RebootRequired = false;
            Updates.Clear();
            Checks.Clear();
            NotifyLists();
            try
            {
                var r = await Task.Run(() => _engine.Analyse((t, d) => SetStatus(t, d), Log));
                _sys = r.Sys;
                FillInfo();
                SetInstalled(r.Installed);

                foreach (var u in r.Updates)
                {
                    u.PropertyChanged += (s, a) => { if (a.PropertyName == nameof(DriverUpdateItem.IsSelected)) NotifyLists(); };
                    Updates.Add(u);
                }
                foreach (var c in r.Checks) Checks.Add(c);
                IgnoredCount = r.IgnoredCount;
                _analysed = true;
                NotifyLists();

                var todo = Updates.Count(u => u.IsSafeForAuto && u.IsSelected);
                var gpuUpdates = Checks.Count(c => c.Status == CheckStatus.Update);
                var missing = Updates.Count(u => u.IsMissingDriver);
                // Son, disque, carte graphique, BIOS, facultatifs : proposés mais jamais cochés d'office (la raison est écrite dessous)
                var careful = Updates.Count(u => !u.IsSafeForAuto);
                if (todo == 0 && gpuUpdates == 0)
                    SetStatus("Tout est à jour", r.WuError ?? (careful > 0
                        ? careful + " pilote(s) plus bas, laissé(s) décoché(s) : le matériel marche, n'y touche que s'il pose problème."
                        : "Aucun pilote à mettre à jour sur ce PC."));
                else
                    SetStatus(todo + gpuUpdates + " mise(s) à jour trouvée(s)",
                        string.Join(" · ", new[]
                        {
                            todo > 0 ? todo + " installable(s) depuis l'appli" : null,
                            missing > 0 ? missing + " pilote(s) manquant(s)" : null,
                            gpuUpdates > 0 ? gpuUpdates + " sur le site du fabricant" : null,
                            careful > 0 ? careful + " à installer seulement si besoin" : null,
                        }.Where(x => x != null)));
            }
            catch (Exception ex)
            {
                SetStatus("L'analyse a échoué", ex.Message);
            }
            finally
            {
                IsBusy = false;
            }

            if (IsAutoMode && Updates.Any(u => u.IsSelected && u.IsSafeForAuto && !u.IsDone))
                await InstallSelectedAsync(auto: true);
        }

        void SetInstalled(List<InstalledDriver> list)
        {
            _installedList = list;
            _installed.Clear();
            foreach (var d in list) _installed.Add(d);
            RefreshInstalledView();
        }

        // ================= Installation =================

        async void Install_Click(object sender, RoutedEventArgs e) => await InstallSelectedAsync(auto: false);

        async Task InstallSelectedAsync(bool auto)
        {
            var selected = Updates.Where(u => u.IsSelected && !u.IsDone && (!auto || u.IsSafeForAuto)).ToList();
            if (selected.Count == 0) return;

            if (!auto)
            {
                var sensitive = selected.Where(u => u.IsSensitive).ToList();
                var risky = selected.Count(u => !u.IsSafeForAuto && !u.IsSensitive);
                var msg = "Installer " + selected.Count + " pilote(s) ?\n\nUn point de restauration et une sauvegarde des pilotes actuels seront faits avant.";
                if (risky > 0) msg += "\n\nAttention : " + risky + " pilote(s) coché(s) ne sont pas clairement plus récents que ceux installés.";
                if (sensitive.Count > 0)
                    msg += "\n\nÀ RISQUE :\n" + string.Join("\n", sensitive.Take(5).Select(u => "• " + u.DisplayName + " : " + u.Status))
                           + "\n\nSi le matériel marche moins bien après, le pilote d'avant est remis tout seul.";
                if (DarkMessageBox.Show(this, msg, "Rsolve Pilotes", MessageBoxButton.YesNo, sensitive.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question,
                        sensitive.Count > 0 ? MessageBoxResult.No : MessageBoxResult.Yes) != MessageBoxResult.Yes)
                    return;
            }

            IsBusy = true;
            try
            {
                OperationResult rp = null;
                await Task.Run(() => _engine.PrepareSafety(selected, (t, d) => SetStatus(t, d), Log, out rp));
                if (rp != null && !rp.Ok && !auto)
                {
                    var go = DarkMessageBox.Show(this, rp.Message + "\n\nContinuer quand même ?", "Rsolve Pilotes",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (go != MessageBoxResult.Yes) { SetStatus("Installation annulée", ""); return; }
                }

                int ok = 0, fail = 0, i = 0;
                foreach (var item in selected)
                {
                    i++;
                    SetStatus("Installation " + i + "/" + selected.Count, item.DisplayName);
                    var current = item;
                    Action<string> onStatus = st => Dispatcher.Invoke(() => current.Status = st);
                    var outcome = await Task.Run(() => _engine.Install(current, onStatus));
                    item.Status = outcome.Message;
                    Log(item.DisplayName + " : " + outcome.Message);
                    if (outcome.Success)
                    {
                        ok++;
                        item.IsDone = true;
                        item.IsSelected = false;
                    }
                    else fail++;
                    if (outcome.RebootRequired) RebootRequired = true;
                }

                SetStatus(fail == 0 ? "Installation terminée" : "Installation terminée avec des erreurs",
                    ok + " installé(s)" + (fail > 0 ? " · " + fail + " en échec (détails dans le journal)" : "")
                    + (RebootRequired ? " · redémarrage nécessaire" : ""));

                SetInstalled(await Task.Run(() => InstalledDriverService.GetAll()));
                RefreshBackups();
                RefreshHistory();
            }
            catch (Exception ex)
            {
                SetStatus("Erreur pendant l'installation", ex.Message);
            }
            finally
            {
                IsBusy = false;
                NotifyLists();
            }
        }

        void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            var target = !AllSelected;
            foreach (var u in Updates.Where(u => !u.IsDone))
                u.IsSelected = target && u.IsSafeForAuto;
            NotifyLists();
        }

        void ItemCheck_Click(object sender, RoutedEventArgs e) => NotifyLists();

        void IgnoreVersion_Click(object sender, RoutedEventArgs e) => Ignore(sender, false);
        void IgnoreDevice_Click(object sender, RoutedEventArgs e) => Ignore(sender, true);

        void Ignore(object sender, bool wholeDevice)
        {
            if (!(sender is FrameworkElement fe) || !(fe.DataContext is DriverUpdateItem item)) return;
            IgnoreService.Add(item, wholeDevice);
            Updates.Remove(item);
            IgnoredCount = IgnoreService.Count;
            Log((wholeDevice ? "Matériel ignoré : " : "Version ignorée : ") + item.DisplayName + (wholeDevice ? "" : " " + item.NewVersion));
            NotifyLists();
        }

        void ClearIgnored_Click(object sender, RoutedEventArgs e)
        {
            if (DarkMessageBox.Show(this, "Réafficher tous les pilotes ignorés ? Ils réapparaîtront à la prochaine analyse.", "Rsolve Pilotes",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            IgnoreService.Clear();
            IgnoredCount = 0;
            Log("Liste des pilotes ignorés vidée");
        }

        void Reboot_Click(object sender, RoutedEventArgs e)
        {
            if (DarkMessageBox.Show(this, "Redémarrer le PC maintenant ? Enregistre ton travail ouvert avant.", "Rsolve Pilotes",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                Proc.Open(OsInfo.SystemTool("shutdown.exe"), "/r /t 5");
        }

        // ================= Pilotes installés =================

        bool FilterInstalled(object o)
        {
            if (!(o is InstalledDriver d)) return false;
            if (_hideInbox && d.IsInbox) return false;
            var q = SearchBox?.Text?.Trim();
            if (string.IsNullOrEmpty(q)) return true;
            return d.DeviceName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                   || d.Provider.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                   || d.DeviceClass.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                   || d.Version.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void RefreshInstalledView()
        {
            InstalledView.Refresh();
            InstalledCount = InstalledView.Cast<object>().Count();
        }

        void Search_TextChanged(object sender, TextChangedEventArgs e)
        {
            SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            RefreshInstalledView();
        }

        void OpenUrl_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.Tag is string url && url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                Proc.OpenAsUser(url);   // jamais un navigateur avec les droits administrateur
        }

        async void Repair_Click(object sender, RoutedEventArgs e)
        {
            var win = new RepairWindow() { Owner = this };
            win.ShowDialog();
            if (win.Changed)
            {
                SetInstalled(await Task.Run(() => InstalledDriverService.GetAll()));
                RefreshBackups();
                RefreshHistory();
            }
        }

        async void Versions_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is FrameworkElement fe) || !(fe.DataContext is InstalledDriver driver)) return;
            var win = new VersionsWindow(driver, _engine) { Owner = this };
            win.ShowDialog();
            if (win.Changed)
            {
                if (win.RebootRequired) RebootRequired = true;
                SetInstalled(await Task.Run(() => InstalledDriverService.GetAll()));
                RefreshBackups();
                RefreshHistory();
            }
        }

        // ================= Rapport =================

        async void ExportReport_Click(object sender, RoutedEventArgs e)
        {
            IsBusy = true;
            try
            {
                if (_sys == null) _sys = await Task.Run(() => SystemInfoService.Get());
                if (_installedList.Count == 0) _installedList = await Task.Run(() => InstalledDriverService.GetAll());
                var r = await Task.Run(() => ReportService.Export(_sys, _installedList, Updates.ToList(), Checks.ToList()));
                Log(r.Message + (r.Ok ? " : " + r.Path : ""));
                if (r.Ok) Proc.OpenAsUser(r.Path);
                else DarkMessageBox.Show(this, r.Message, "Rsolve Pilotes", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally { IsBusy = false; }
        }

        // ================= Mise à jour de l'appli =================

        async void ApplyUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_update == null) return;
            if (DarkMessageBox.Show(this, "Installer la version " + _update.Version.ToString(3) + " ? L'appli va se fermer puis se relancer.",
                    "Rsolve Pilotes", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            IsBusy = true;
            var info = _update;
            var r = await Task.Run(() => UpdateService.Apply(info));
            Log(r.Message);
            if (r.Ok) { IsBusy = false; Application.Current.Shutdown(); }
            else
            {
                IsBusy = false;
                DarkMessageBox.Show(this, r.Message, "Rsolve Pilotes", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // ================= Sauvegardes =================

        void RefreshBackups()
        {
            Backups.Clear();
            foreach (var b in BackupService.List()) Backups.Add(b);
            Notify(nameof(BackupsEmpty));
        }

        async void RestorePoint_Click(object sender, RoutedEventArgs e)
        {
            IsBusy = true;
            BackupStatus = "Création du point de restauration…";
            var r = await Task.Run(() => BackupService.CreateRestorePoint("Rsolve Pilotes - point manuel"));
            if (!r.Ok && r.Message.IndexOf("désactivée", StringComparison.OrdinalIgnoreCase) >= 0
                && DarkMessageBox.Show(this, "La protection du système (points de restauration) est désactivée sur ce PC.\n\nL'activer maintenant ? Windows réserve alors un peu de place sur le disque.",
                    "Rsolve Pilotes", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                var en = await Task.Run(() => BackupService.EnableSystemProtection());
                Log(en.Message);
                r = en.Ok ? await Task.Run(() => BackupService.CreateRestorePoint("Rsolve Pilotes - point manuel")) : en;
            }
            BackupStatus = r.Message;
            Log(r.Message);
            IsBusy = false;
        }

        async void BackupAll_Click(object sender, RoutedEventArgs e)
        {
            if (DarkMessageBox.Show(this, "Sauvegarder tous les pilotes installés ?\n\nAvec les pilotes de carte graphique, ça peut prendre quelques minutes et peser plusieurs Go.",
                    "Rsolve Pilotes", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            IsBusy = true;
            BackupStatus = "Sauvegarde de tous les pilotes en cours…";
            var r = await Task.Run(() => BackupService.ExportAll());
            BackupStatus = r.Message;
            Log(r.Message + (r.Ok ? " : " + r.Path : ""));
            RefreshBackups();
            IsBusy = false;
        }

        async void RestoreBackup_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button b) || !(b.Tag is string path)) return;
            if (DarkMessageBox.Show(this, "Réinstaller les pilotes de cette sauvegarde ?\n\n" + path, "Rsolve Pilotes",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            IsBusy = true;
            BackupStatus = "Restauration en cours…";
            var r = await Task.Run(() => BackupService.Restore(path));
            BackupStatus = r.Message;
            Log(r.Message);
            IsBusy = false;
        }

        void DeleteBackup_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button b) || !(b.Tag is string path)) return;
            if (DarkMessageBox.Show(this, "Supprimer définitivement cette sauvegarde ?\n\n" + path, "Rsolve Pilotes",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            var r = BackupService.Delete(path);
            BackupStatus = r.Message;
            RefreshBackups();
        }

        void OpenBackupFolder_Click(object sender, RoutedEventArgs e) => Proc.OpenAsUser(BackupService.Root);

        void OpenRstrui_Click(object sender, RoutedEventArgs e) => Proc.Open(OsInfo.SystemTool("rstrui.exe"));

        // ================= Historique =================

        void RefreshHistory()
        {
            History.Clear();
            foreach (var h in HistoryService.Load()) History.Add(h);
            Notify(nameof(HistoryEmpty));
        }

        void OpenHistoryFile_Click(object sender, RoutedEventArgs e) => Proc.OpenAsUser(HistoryService.FilePath);

        // ================= Fermeture =================

        /// <summary>Quitter au milieu d'une installation de pilote peut laisser le matériel sans pilote : on prévient.</summary>
        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (!IsBusy || Application.Current.MainWindow != this) return;
            if (DarkMessageBox.Show(this, "Une opération est en cours (analyse, installation ou sauvegarde).\n\nFermer pendant l'installation d'un pilote peut laisser un matériel sans pilote. Fermer quand même ?",
                    "Rsolve Pilotes", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) e.Cancel = true;
        }

        // ================= Navigation =================

        void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (PageDrivers == null || PageHistory == null) return;
            PageDrivers.Visibility = NavDrivers.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageBackups.Visibility = NavBackups.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageHistory.Visibility = NavHistory.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageInfo.Visibility = NavInfo.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            if (NavBackups.IsChecked == true) RefreshBackups();
            if (NavHistory.IsChecked == true) RefreshHistory();
        }
    }
}
