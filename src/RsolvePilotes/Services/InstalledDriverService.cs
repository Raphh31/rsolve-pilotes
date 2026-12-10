using System;
using System.Collections.Generic;
using System.Linq;
using RsolvePilotes.Infra;
using RsolvePilotes.Models;

namespace RsolvePilotes.Services
{
    /// <summary>Inventaire des pilotes installés (Win32_PnPSignedDriver).</summary>
    public static class InstalledDriverService
    {
        public static List<InstalledDriver> GetAll()
        {
            var list = new List<InstalledDriver>();
            var rows = Wmi.Query(
                "SELECT DeviceName, DeviceClass, Manufacturer, DriverProviderName, DriverVersion, DriverDate, " +
                "Signer, IsSigned, InfName, HardWareID, DeviceID FROM Win32_PnPSignedDriver");

            foreach (var r in rows)
            {
                var name = Wmi.Str(r, "DeviceName");
                var version = Wmi.Str(r, "DriverVersion");
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(version)) continue;

                bool signed = false;
                bool.TryParse(Wmi.Str(r, "IsSigned"), out signed);

                list.Add(new InstalledDriver
                {
                    DeviceName = name,
                    DeviceClass = PrettyClass(Wmi.Str(r, "DeviceClass")),
                    RawClass = Wmi.Str(r, "DeviceClass").ToUpperInvariant(),
                    Manufacturer = Wmi.Str(r, "Manufacturer"),
                    Provider = Wmi.Str(r, "DriverProviderName"),
                    Version = version,
                    Date = Wmi.Date(Wmi.Str(r, "DriverDate")),
                    Signer = Wmi.Str(r, "Signer"),
                    IsSigned = signed,
                    InfName = Wmi.Str(r, "InfName"),
                    HardwareId = Wmi.Str(r, "HardWareID"),
                    DeviceId = Wmi.Str(r, "DeviceID"),
                });
            }

            // Un même périphérique peut apparaître plusieurs fois : on garde une ligne par appareil
            return list
                .GroupBy(d => d.DeviceId.Length > 0 ? d.DeviceId : d.DeviceName + d.Version)
                .Select(g => g.First())
                .OrderBy(d => d.DeviceClass)
                .ThenBy(d => d.DeviceName)
                .ToList();
        }

        static readonly Dictionary<string, string> ClassNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "DISPLAY", "Affichage" }, { "NET", "Réseau" }, { "MEDIA", "Audio / vidéo" },
            { "AUDIOENDPOINT", "Sortie audio" }, { "BLUETOOTH", "Bluetooth" }, { "USB", "USB" },
            { "HIDCLASS", "Périphérique HID" }, { "KEYBOARD", "Clavier" }, { "MOUSE", "Souris" },
            { "SYSTEM", "Système" }, { "HDC", "Contrôleur de stockage" }, { "SCSIADAPTER", "Contrôleur de stockage" },
            { "DISKDRIVE", "Disque" }, { "MONITOR", "Écran" }, { "PRINTER", "Imprimante" },
            { "IMAGE", "Caméra / scanner" }, { "CAMERA", "Caméra" }, { "BIOMETRIC", "Biométrie" },
            { "PROCESSOR", "Processeur" }, { "VOLUME", "Volume" }, { "VOLUMESNAPSHOT", "Volume" },
            { "SOFTWAREDEVICE", "Périphérique logiciel" }, { "SOFTWARECOMPONENT", "Composant logiciel" },
            { "FIRMWARE", "Firmware" }, { "SECURITYDEVICES", "Sécurité" }, { "BATTERY", "Batterie" },
            { "PORTS", "Ports" }, { "SMARTCARDREADER", "Lecteur de carte" }, { "EXTENSION", "Extension" },
        };

        static string PrettyClass(string raw)
            => string.IsNullOrEmpty(raw) ? "Autre" : ClassNames.TryGetValue(raw, out var fr) ? fr : raw;

        /// <summary>Trouve le pilote installé correspondant à un ID matériel Windows Update.</summary>
        public static InstalledDriver MatchByHardwareId(IEnumerable<InstalledDriver> installed, string hwid)
        {
            if (string.IsNullOrEmpty(hwid)) return null;
            return installed.FirstOrDefault(d =>
                       d.HardwareId.Equals(hwid, StringComparison.OrdinalIgnoreCase))
                   ?? installed.FirstOrDefault(d =>
                       d.DeviceId.StartsWith(hwid, StringComparison.OrdinalIgnoreCase)
                       || (d.HardwareId.Length > 0 && hwid.StartsWith(d.HardwareId, StringComparison.OrdinalIgnoreCase)));
        }
    }
}
