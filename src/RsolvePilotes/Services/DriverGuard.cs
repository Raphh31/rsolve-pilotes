using System;
using System.Linq;
using System.Threading;
using Microsoft.Win32;
using RsolvePilotes.Infra;

namespace RsolvePilotes.Services
{
    /// <summary>
    /// Garde-fou des installations de pilotes : on note l'état du périphérique avant (fonctionne ? pilote en place ?
    /// sorties son actives ?), on le relit après, et s'il marche moins bien, on remet tout de suite le pilote d'avant.
    /// Comme un technicien qui vérifie que le son sort encore avant de passer au pilote suivant.
    /// </summary>
    public static class DriverGuard
    {
        public class Snapshot
        {
            public string InstanceId = "";
            public bool Present = true;
            public int Problem;
            public string Inf = "";
            public string Version = "";
            public string[] Ids = new string[0];
            public bool Audio;
            public int ActiveOutputs = -1;     // -1 : non compté (pas un périphérique son)
        }

        /// <summary>État du périphérique, ou null s'il est introuvable (rien à contrôler).</summary>
        public static Snapshot Take(string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return null;
            try
            {
                var where = " WHERE DeviceID='" + instanceId.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
                System.Management.ManagementBaseObject o;
                bool hasPresent = true;
                try { o = Wmi.Query("SELECT PNPClass, Name, HardwareID, CompatibleID, ConfigManagerErrorCode, Present FROM Win32_PnPEntity" + where).FirstOrDefault(); }
                catch
                {
                    hasPresent = false;
                    o = Wmi.Query("SELECT PNPClass, Name, HardwareID, CompatibleID, ConfigManagerErrorCode FROM Win32_PnPEntity" + where).FirstOrDefault();
                }
                if (o == null) return new Snapshot { InstanceId = instanceId, Present = false };
                var hw = Wmi.Raw(o, "HardwareID") as string[] ?? new string[0];
                var compat = Wmi.Raw(o, "CompatibleID") as string[] ?? new string[0];
                var s = new Snapshot
                {
                    InstanceId = instanceId,
                    Present = !hasPresent || !string.Equals(Wmi.Str(o, "Present"), "False", StringComparison.OrdinalIgnoreCase),
                    Ids = hw.Concat(compat).ToArray(),
                    Audio = DeviceRules.IsAudio(Wmi.Str(o, "PNPClass"), hw.Concat(compat).ToArray(), Wmi.Str(o, "Name")),
                };
                int.TryParse(Wmi.Str(o, "ConfigManagerErrorCode"), out s.Problem);
                var d = Wmi.Query("SELECT InfName, DriverVersion FROM Win32_PnPSignedDriver" + where).FirstOrDefault();
                if (d != null) { s.Inf = Wmi.Str(d, "InfName"); s.Version = Wmi.Str(d, "DriverVersion"); }
                if (s.Audio) s.ActiveOutputs = ActiveOutputs();
                return s;
            }
            catch { return null; }
        }

        /// <summary>Sorties son actives (haut-parleurs, casque, écran HDMI branché…), -1 si illisible.</summary>
        public static int ActiveOutputs()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render"))
                {
                    if (k == null) return -1;
                    int n = 0;
                    foreach (var name in k.GetSubKeyNames())
                        using (var e = k.OpenSubKey(name))
                            if (e?.GetValue("DeviceState") is int state && state == 1) n++;   // 1 = DEVICE_STATE_ACTIVE
                    return n;
                }
            }
            catch { return -1; }
        }

        /// <summary>
        /// Contrôle après installation. Retourne null si le périphérique va bien (ou pas pire qu'avant),
        /// sinon le message à afficher : ce qui n'allait plus et si le pilote d'avant a été remis.
        /// fallback : autre façon de remettre le pilote d'avant si son paquet n'est plus sur le PC (sauvegarde).
        /// </summary>
        public static string Verify(Snapshot before, bool rebootRequired, Action<string> onStatus, Func<string> fallback = null)
        {
            if (before == null) return null;
            onStatus?.Invoke("Contrôle du périphérique…");
            DeviceRepairService.Rescan();
            string why = null;
            Snapshot after = null;
            // Le son met quelques secondes à revenir après un changement de pilote : on laisse jusqu'à 20 s
            for (int i = 0; i < 8; i++)
            {
                Thread.Sleep(2500);
                after = Take(before.InstanceId);
                if (after == null) return null;
                why = DeviceRules.WorseAfterInstall(before.Present, before.Problem, after.Present, after.Problem,
                    before.ActiveOutputs, after.ActiveOutputs, rebootRequired);
                if (why == null) return null;
            }

            onStatus?.Invoke("Problème après installation (" + why + ") : remise du pilote d'avant…");
            string err;
            if (!string.IsNullOrEmpty(before.Inf) && !string.Equals(before.Inf, after.Inf, StringComparison.OrdinalIgnoreCase))
                err = DeviceRepairService.ForceStoreDriver(before.Inf, before.Ids, out _);
            else
                err = "le pilote d'avant n'est pas connu.";
            if (err != null && fallback != null) err = fallback();
            DeviceRepairService.Rescan();

            var version = string.IsNullOrEmpty(before.Version) ? "" : " (" + before.Version + ")";
            return err == null
                ? "Annulé : " + why + " après l'installation, pilote d'avant" + version + " remis"
                : "ATTENTION : " + why + " après l'installation, et le pilote d'avant n'a pas pu être remis (" + err.TrimEnd('.') + "). "
                  + "Module « Périphérique disparu » > Remettre la version d'avant, ou le point de restauration créé avant";
        }
    }
}
