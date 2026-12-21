using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace RsolvePilotes.Infra
{
    /// <summary>
    /// Ouvre une page web, un fichier ou un dossier avec les droits NORMAUX de l'utilisateur. L'appli tourne en
    /// administrateur : lancé directement, le navigateur hériterait de ces droits, et une page piégée aurait la main sur
    /// tout le PC. On passe donc par le Bureau (Explorateur), qui lance le programme à sa place.
    /// </summary>
    public static class DesktopShell
    {
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

        /// <summary>
        /// Shell.Application > Windows > bureau > Document.Application.ShellExecute : l'objet « Application » obtenu
        /// ainsi appartient à explorer.exe, donc le programme démarre avec les droits de l'Explorateur.
        /// </summary>
        public static bool Open(string target, string args)
        {
            var done = false;
            // COM de l'Explorateur : fil STA à part, avec un délai (un Explorateur bloqué ne doit pas figer l'appli)
            var t = new Thread(() =>
            {
                object app = null, windows = null, desktop = null, doc = null, shell = null;
                try
                {
                    app = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                    windows = Call(app, "Windows", BindingFlags.InvokeMethod);
                    var p = new object[] { 0, 0, 8, 0, 1 };   // SWC_DESKTOP, SWFO_NEEDDISPATCH
                    var byRef = new ParameterModifier(5);
                    byRef[3] = true;
                    desktop = windows.GetType().InvokeMember("FindWindowSW", BindingFlags.InvokeMethod, null, windows, p, new[] { byRef }, null, null);
                    if (desktop == null) return;
                    doc = Call(desktop, "Document", BindingFlags.GetProperty);
                    shell = Call(doc, "Application", BindingFlags.GetProperty);
                    AllowSetForegroundWindow(-1);
                    Call(shell, "ShellExecute", BindingFlags.InvokeMethod, target, args ?? "", "", "open", 1);
                    done = true;
                }
                catch { }
                finally
                {
                    foreach (var o in new[] { shell, doc, desktop, windows, app })
                        try { if (o != null) Marshal.ReleaseComObject(o); } catch { }
                }
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(6000);
            return done;
        }

        static object Call(object o, string member, BindingFlags kind, params object[] args)
            => o.GetType().InvokeMember(member, kind, null, o, args);
    }
}
