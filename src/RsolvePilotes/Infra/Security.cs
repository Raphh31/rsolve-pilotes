using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RsolvePilotes.Infra
{
    /// <summary>
    /// Dossiers temporaires protégés. L'appli tourne en administrateur : si elle écrivait un script ou un exe
    /// dans le dossier TEMP de l'utilisateur, un programme sans droits pourrait le remplacer juste avant
    /// qu'il soit exécuté. Ici, les fichiers vont dans Windows\Temp (où un utilisateur ne peut ni lire ni
    /// modifier les fichiers des autres), dans un sous-dossier réservé aux administrateurs et à SYSTEM.
    /// </summary>
    public static class SecureTemp
    {
        static string Root()
        {
            try
            {
                var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (string.IsNullOrEmpty(win)) win = Environment.GetEnvironmentVariable("SystemRoot");
                if (!string.IsNullOrEmpty(win))
                {
                    var dir = Path.Combine(win, "Temp");
                    if (Directory.Exists(dir)) return dir;
                }
            }
            catch { }
            return Path.GetTempPath();
        }

        /// <summary>Crée un dossier neuf, au nom imprévisible, accessible seulement aux administrateurs et à SYSTEM.</summary>
        public static string NewDirectory(string prefix)
        {
            var dir = Path.Combine(Root(), prefix + "-" + Guid.NewGuid().ToString("N"));
            try
            {
                var sec = new DirectorySecurity();
                sec.SetAccessRuleProtection(true, false);
                foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
                {
                    sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                }
                Directory.CreateDirectory(dir, sec);
            }
            catch
            {
                // Système de fichiers sans droits (FAT, WinPE en RAM) : dossier simple, nom toujours imprévisible
                Directory.CreateDirectory(dir);
            }
            return dir;
        }

        public static void Delete(string dir)
        {
            try { if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>Vérification des signatures numériques (Authenticode) et des empreintes SHA-256.</summary>
    public static class Authenticode
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        class WinTrustFileInfo
        {
            public uint cbStruct = (uint)Marshal.SizeOf(typeof(WinTrustFileInfo));
            public string pcwszFilePath;
            public IntPtr hFile = IntPtr.Zero;
            public IntPtr pgKnownSubject = IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential)]
        class WinTrustData
        {
            public uint cbStruct = (uint)Marshal.SizeOf(typeof(WinTrustData));
            public IntPtr pPolicyCallbackData = IntPtr.Zero;
            public IntPtr pSIPClientData = IntPtr.Zero;
            public uint dwUIChoice = 2;          // WTD_UI_NONE
            public uint fdwRevocationChecks = 0; // WTD_REVOKE_NONE : marche aussi hors ligne
            public uint dwUnionChoice = 1;       // WTD_CHOICE_FILE
            public IntPtr pFile;
            public uint dwStateAction = 0;
            public IntPtr hWVTStateData = IntPtr.Zero;
            public IntPtr pwszURLReference = IntPtr.Zero;
            public uint dwProvFlags = 0;
            public uint dwUIContext = 0;
            public IntPtr pSignatureSettings = IntPtr.Zero;
        }

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, [In] WinTrustData data);

        static readonly Guid GenericVerifyV2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        /// <summary>Vrai si le fichier porte une signature valide reconnue par Windows.</summary>
        public static bool IsValid(string path)
        {
            var info = new WinTrustFileInfo { pcwszFilePath = path };
            var pInfo = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WinTrustFileInfo)));
            try
            {
                Marshal.StructureToPtr(info, pInfo, false);
                return WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, new WinTrustData { pFile = pInfo }) == 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                Marshal.DestroyStructure(pInfo, typeof(WinTrustFileInfo));
                Marshal.FreeHGlobal(pInfo);
            }
        }

        /// <summary>Nom de l'éditeur (CN du certificat de signature), "" si non signé.</summary>
        public static string Signer(string path)
        {
            try
            {
                var cert = X509Certificate.CreateFromSignedFile(path);
                var m = Regex.Match(cert.Subject ?? "", @"CN=(""[^""]+""|[^,]+)");
                return m.Success ? m.Groups[1].Value.Trim('"') : cert.Subject;
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// Signature valide ET éditeur attendu (ex. « Microsoft », « Intel ») : le nom du certificat ou son
        /// organisation doit commencer par ce nom (« NotMicrosoft Ltd » est refusé).
        /// </summary>
        public static bool IsSignedBy(string path, string publisher)
        {
            if (!IsValid(path)) return false;
            try { return SignatureRules.SignerMatches(X509Certificate.CreateFromSignedFile(path).Subject, publisher); }
            catch { return false; }
        }

        public static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                return string.Concat(sha.ComputeHash(f).Select(b => b.ToString("x2")));
        }
    }

    /// <summary>
    /// Empreintes des outils téléchargés, gardées dans HKLM (modifiable seulement par un administrateur).
    /// Un outil rangé à côté de l'exe n'est relancé que s'il n'a pas changé depuis son téléchargement.
    /// </summary>
    public static class TrustStore
    {
        const string KeyPath = @"SOFTWARE\Rsolve\OutilsVerifies";

        public static void Remember(string path)
        {
            try
            {
                using (var k = Registry.LocalMachine.CreateSubKey(KeyPath))
                    k?.SetValue(Path.GetFileName(path).ToLowerInvariant(), Authenticode.Sha256(path));
            }
            catch { }
        }

        public static bool IsKnown(string path)
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(KeyPath))
                {
                    var expected = k?.GetValue(Path.GetFileName(path).ToLowerInvariant()) as string;
                    return !string.IsNullOrEmpty(expected) && string.Equals(expected, Authenticode.Sha256(path), StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
