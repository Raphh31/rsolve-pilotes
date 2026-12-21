using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace RsolvePilotes
{
    /// <summary>Barre de titre sombre, comme le reste de l'appli (Windows 10 1809 et plus ; sans effet avant).</summary>
    static class DarkTitle
    {
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static void Apply(Window w)
        {
            w.SourceInitialized += (s, e) =>
            {
                try
                {
                    var h = new WindowInteropHelper(w).Handle;
                    int on = 1;
                    if (DwmSetWindowAttribute(h, 20, ref on, 4) != 0) DwmSetWindowAttribute(h, 19, ref on, 4);
                }
                catch { }
            };
        }
    }

    /// <summary>Boîte de message aux couleurs de Rsolve, à la place de celle de Windows (blanche). S'utilise pareil.</summary>
    public class DarkMessageBox : Window
    {
        MessageBoxResult _result;

        static object Res(string key) => Application.Current.FindResource(key);

        internal DarkMessageBox(string text, string caption, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult defaultResult)
        {
            DarkTitle.Apply(this);
            Title = caption;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Background = (Brush)Res("BgBrush");
            Foreground = (Brush)Res("TextBrush");
            FontFamily = (FontFamily)Res("UiFont");
            FontSize = 13;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var (symbol, color, soft) =
                image == MessageBoxImage.Error ? ("×", "DangerBrush", "DangerSoftBrush")
                : image == MessageBoxImage.Warning ? ("!", "WarningBrush", "WarningSoftBrush")
                : image == MessageBoxImage.Question ? ("?", "AccentBrush", "AccentSoftBrush")
                : ("i", "AccentBrush", "AccentSoftBrush");

            var root = new DockPanel { Margin = new Thickness(22, 20, 22, 18) };
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            DockPanel.SetDock(row, Dock.Bottom);
            root.Children.Add(row);
            var icon = new Border
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = (Brush)Res(soft), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 16, 0),
                Child = new TextBlock { Text = symbol, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = (Brush)Res(color), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            DockPanel.SetDock(icon, Dock.Left);
            root.Children.Add(icon);
            root.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, MinWidth = 240, LineHeight = 19, VerticalAlignment = VerticalAlignment.Center });
            Content = root;

            var no = defaultResult == MessageBoxResult.No || defaultResult == MessageBoxResult.Cancel;
            void Add(string label, MessageBoxResult result, bool main, bool cancel)
            {
                var b = new Button { Content = label, MinWidth = 88, Margin = new Thickness(10, 0, 0, 0), IsDefault = main, IsCancel = cancel, Style = (Style)Res(main ? "PrimaryButton" : "SecondaryButton") };
                b.Click += (s, e) => { _result = result; Close(); };
                row.Children.Add(b);
            }
            // Fermer par la croix ou Échap = la réponse qui ne fait rien
            switch (buttons)
            {
                case MessageBoxButton.YesNo:
                    _result = MessageBoxResult.No;
                    Add("Oui", MessageBoxResult.Yes, !no, false);
                    Add("Non", MessageBoxResult.No, no, true);
                    break;
                case MessageBoxButton.OKCancel:
                    _result = MessageBoxResult.Cancel;
                    Add("OK", MessageBoxResult.OK, !no, false);
                    Add("Annuler", MessageBoxResult.Cancel, no, true);
                    break;
                default:
                    _result = MessageBoxResult.OK;
                    Add("OK", MessageBoxResult.OK, true, true);
                    break;
            }
        }

        public static MessageBoxResult Show(Window owner, string text, string caption, MessageBoxButton buttons = MessageBoxButton.OK,
            MessageBoxImage image = MessageBoxImage.Information, MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            var w = new DarkMessageBox(text, caption, buttons, image, defaultResult);
            if (owner != null && owner.IsLoaded) w.Owner = owner; else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            w.ShowDialog();
            return w._result;
        }
    }
}
