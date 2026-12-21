using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RsolvePilotes.Models;

namespace RsolvePilotes
{
    /// <summary>
    /// Images de chaque écran, pour relire l'interface : « RsolvePilotes.exe /captures dossier » (utilisé par GitHub).
    /// Lectures seulement : l'analyse est lancée, rien n'est installé.
    /// </summary>
    public partial class MainWindow
    {
        internal async Task CaptureAsync(string dir)
        {
            Directory.CreateDirectory(dir);
            try
            {
                _isAutoMode = false;
                await Task.Delay(8000);
                Save(this, dir, "1_accueil");
                await AnalyseAsync();
                await Task.Delay(500);
                Save(this, dir, "2_analyse");
                // Exemples, pour voir chaque cas même si la machine de test n'a rien à mettre à jour
                Updates.Add(new DriverUpdateItem { Title = "Intel Wi-Fi 6 AX200", Model = "Intel(R) Wi-Fi 6 AX200 160MHz", DriverClass = "Réseau", Provider = "Intel", InstalledVersion = "22.150.0.3", NewVersion = "23.60.1.2", Date = DateTime.Today, SizeBytes = 42000000, IsSelected = true });
                Updates.Add(new DriverUpdateItem { Title = "Realtek Audio", Model = "Realtek(R) Audio", DriverClass = "Son", Provider = "Realtek", InstalledVersion = "6.0.9500.1", NewVersion = "6.0.9600.1", Date = DateTime.Today, IsSensitive = true, Status = "Le son marche : à installer seulement s'il pose problème." });
                NotifyLists();
                await Task.Delay(500);
                Save(this, dir, "3_exemples");
                foreach (var (nav, name) in new[] { (NavBackups, "4_sauvegardes"), (NavHistory, "5_historique"), (NavInfo, "6_infos") })
                {
                    nav.IsChecked = true;
                    await Task.Delay(800);
                    Save(this, dir, name);
                }
                var box = new DarkMessageBox("Installer 2 pilote(s) ?\n\nUn point de restauration et une sauvegarde des pilotes actuels seront faits avant.\n\nÀ RISQUE :\n• Realtek(R) Audio : le son marche, à installer seulement s'il pose problème.",
                    "Rsolve Pilotes", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) { Owner = this };
                box.Show();
                await Task.Delay(500);
                Save(box, dir, "7_message");
                box.Close();
                var repair = new RepairWindow { Owner = this };
                repair.Show();
                await Task.Delay(15000);
                Save(repair, dir, "8_reparation");
                repair.Close();
            }
            catch (Exception ex) { File.AppendAllText(Path.Combine(dir, "erreurs.txt"), ex + Environment.NewLine); }
            IsBusy = false;
            Application.Current.Shutdown(0);
        }

        static void Save(Window w, string dir, string name)
        {
            var root = (FrameworkElement)w.Content;
            double width = root.ActualWidth + root.Margin.Left + root.Margin.Right, height = root.ActualHeight + root.Margin.Top + root.Margin.Bottom;
            var v = new DrawingVisual();
            using (var dc = v.RenderOpen())
            {
                dc.DrawRectangle(w.Background, null, new Rect(0, 0, width, height));
                dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(root.Margin.Left, root.Margin.Top, root.ActualWidth, root.ActualHeight));
            }
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, PixelFormats.Pbgra32);
            bmp.Render(v);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = File.Create(Path.Combine(dir, name + ".png"))) png.Save(f);
        }
    }
}
