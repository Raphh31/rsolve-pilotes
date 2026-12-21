using System;
using System.Collections.Generic;
using RsolvePilotes.Infra;

namespace RsolvePilotes.Models
{
    public enum BadgeKind { Whql, Windows, Signed, Unsigned }

    public enum CheckStatus { UpToDate, Update, Info, Warning, Error }

    /// <summary>Pilote installé sur le PC (lu via WMI).</summary>
    public class InstalledDriver
    {
        public string DeviceName { get; set; } = "";
        public string DeviceClass { get; set; } = "";
        public string RawClass { get; set; } = "";
        public string Manufacturer { get; set; } = "";
        public string Provider { get; set; } = "";
        public string Version { get; set; } = "";
        public DateTime? Date { get; set; }
        public string Signer { get; set; } = "";
        public bool IsSigned { get; set; }
        public string InfName { get; set; } = "";
        public string HardwareId { get; set; } = "";
        public string DeviceId { get; set; } = "";

        public string DateText => Format.Date(Date);
        public string AgeText => Format.Age(Date);

        /// <summary>Pilote fourni d'origine par Microsoft avec Windows.</summary>
        public bool IsInbox =>
            Provider.Equals("Microsoft", StringComparison.OrdinalIgnoreCase)
            && !InfName.StartsWith("oem", StringComparison.OrdinalIgnoreCase);

        public bool IsOemPackage => InfName.StartsWith("oem", StringComparison.OrdinalIgnoreCase);

        /// <summary>Le bouton « Versions » n'a de sens que pour un vrai pilote de fabricant identifiable.</summary>
        public bool CanListVersions => !IsInbox && Hw.Key(HardwareId) != null
                                       && !RawClass.Equals("DISPLAY", StringComparison.OrdinalIgnoreCase);

        public BadgeKind Badge
        {
            get
            {
                if (Signer.IndexOf("Hardware Compatibility Publisher", StringComparison.OrdinalIgnoreCase) >= 0)
                    return BadgeKind.Whql;
                if (Signer.StartsWith("Microsoft Windows", StringComparison.OrdinalIgnoreCase))
                    return BadgeKind.Windows;
                return IsSigned ? BadgeKind.Signed : BadgeKind.Unsigned;
            }
        }

        public string BadgeText
        {
            get
            {
                switch (Badge)
                {
                    case BadgeKind.Whql: return "WHQL";
                    case BadgeKind.Windows: return "Windows";
                    case BadgeKind.Signed: return "Signé";
                    default: return "Non signé";
                }
            }
        }

        public string SubLine
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrEmpty(DeviceClass)) parts.Add(DeviceClass);
                if (!string.IsNullOrEmpty(Provider)) parts.Add(Provider);
                return string.Join(" · ", parts);
            }
        }
    }

    /// <summary>Mise à jour de pilote proposée par Windows Update.</summary>
    public class DriverUpdateItem : ObservableObject
    {
        public string Title { get; set; } = "";
        public string DriverClass { get; set; } = "";
        public string Provider { get; set; } = "";
        public string Model { get; set; } = "";
        public string HardwareId { get; set; } = "";
        public string NewVersion { get; set; } = "";
        public string InstalledVersion { get; set; } = "";
        public string InstalledInf { get; set; } = "";
        public DateTime? Date { get; set; }
        public long SizeBytes { get; set; }

        /// <summary>Windows Update propose parfois un pilote plus ancien que celui installé.</summary>
        public bool IsOlderThanInstalled { get; set; }

        /// <summary>Numérotation différente de celle installée : plus récent seulement d'après la date.</summary>
        public bool IsSchemeMismatch { get; set; }

        /// <summary>Périphérique qui n'avait aucun pilote.</summary>
        public bool IsMissingDriver { get; set; }

        /// <summary>Clé utilisée pour ignorer ce matériel.</summary>
        public string IgnoreKey => Hw.Key(HardwareId) ?? Title;

        /// <summary>Objet COM Windows Update (IUpdate).</summary>
        public object WuUpdate { get; set; }

        /// <summary>Identifiant de la mise à jour dans le Catalogue Microsoft Update.</summary>
        public string CatalogId { get; set; } = "";

        public bool IsCatalog => !string.IsNullOrEmpty(CatalogId);

        public string Source => IsCatalog ? "Catalogue Microsoft" : "Windows Update";

        public string BadgeLabel => IsCatalog ? "Signé Microsoft" : "WHQL";

        /// <summary>
        /// Pilote à risque (son, contrôleur de disque, BIOS, carte graphique, pilote facultatif d'un matériel qui
        /// marche) : voir DeviceRules.UpdateCaution. Jamais coché ni installé d'office ; la raison est dans Status.
        /// </summary>
        public bool IsSensitive { get; set; }

        /// <summary>Rangé par Windows Update dans « Mises à jour facultatives ».</summary>
        public bool IsOptional { get; set; }

        /// <summary>Instance du périphérique visé (pour relire tous ses identifiants avant d'installer).</summary>
        public string DeviceId { get; set; } = "";

        /// <summary>Peut être installé sans confirmation (scénario « PC neuf »).</summary>
        public bool IsSafeForAuto => !IsOlderThanInstalled && !IsSchemeMismatch && !IsSensitive;

        public string DisplayName => string.IsNullOrEmpty(Model) ? Title : Model;

        public string SubLine
        {
            get
            {
                var parts = new List<string> { Source };
                if (!string.IsNullOrEmpty(DriverClass)) parts.Add(DriverClass);
                if (!string.IsNullOrEmpty(Provider)) parts.Add(Provider);
                if (Date.HasValue) parts.Add(Format.Date(Date));
                if (SizeBytes > 0) parts.Add(Format.Size(SizeBytes));
                return string.Join(" · ", parts);
            }
        }

        public string VersionLine
        {
            get
            {
                var to = string.IsNullOrEmpty(NewVersion) ? "nouvelle version" : NewVersion;
                if (IsMissingDriver) return "Aucun pilote  →  " + to;
                return string.IsNullOrEmpty(InstalledVersion) ? to : InstalledVersion + "  →  " + to;
            }
        }

        bool _isSelected;
        public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

        string _status = "";
        public string Status { get => _status; set => Set(ref _status, value); }

        bool _isDone;
        public bool IsDone { get => _isDone; set => Set(ref _isDone, value); }
    }

    /// <summary>Vérification qui renvoie vers un site (GPU, carte mère, chipset).</summary>
    public class LinkCheckItem
    {
        public string Category { get; set; } = "";
        public string Name { get; set; } = "";
        public string Installed { get; set; } = "";
        public string Latest { get; set; } = "";
        public string Note { get; set; } = "";
        public CheckStatus Status { get; set; } = CheckStatus.Info;
        public string Url { get; set; } = "";
        public string UrlLabel { get; set; } = "Ouvrir";
        public string Url2 { get; set; } = "";
        public string Url2Label { get; set; } = "";
        public bool IsWhql { get; set; }

        public bool HasUrl => !string.IsNullOrEmpty(Url);
        public bool HasUrl2 => !string.IsNullOrEmpty(Url2);

        public string StatusText
        {
            get
            {
                switch (Status)
                {
                    case CheckStatus.UpToDate: return "À jour";
                    case CheckStatus.Update: return "Mise à jour dispo";
                    case CheckStatus.Warning: return "À vérifier";
                    case CheckStatus.Error: return "Vérif impossible";
                    default: return "Lien direct";
                }
            }
        }

        public string VersionLine
        {
            get
            {
                if (string.IsNullOrEmpty(Installed) && string.IsNullOrEmpty(Latest)) return "";
                if (string.IsNullOrEmpty(Latest)) return "Installé : " + Installed;
                return "Installé : " + (string.IsNullOrEmpty(Installed) ? "?" : Installed) + "   ·   Dernier : " + Latest
                       + (IsWhql ? "  (WHQL)" : "");
            }
        }
    }

    /// <summary>Périphérique présent mais sans pilote ou en erreur.</summary>
    public class MissingDevice
    {
        public string Name = "";
        public string DeviceId = "";
        public string ClassName = "";
        public string[] HardwareIds = new string[0];
        public int ErrorCode;

        public string ErrorText
        {
            get
            {
                switch (ErrorCode)
                {
                    case 28: return "Aucun pilote installé pour ce périphérique";
                    case 1: return "Périphérique mal configuré (pilote manquant)";
                    case 10: return "Le périphérique ne démarre pas (pilote à remplacer)";
                    case 18: return "Pilote à réinstaller";
                    case 31: return "Windows ne peut pas charger le pilote";
                    case 39: return "Pilote corrompu ou absent";
                    default: return "Périphérique en erreur (code " + ErrorCode + ")";
                }
            }
        }
    }

    /// <summary>Une version d'un pilote dans le Catalogue Microsoft.</summary>
    public class CatalogVersion
    {
        public string Id = "";
        public string Title = "";
        public string Version = "";
        public DateTime? Date;
        public long SizeBytes;
    }

    public class HistoryEntry
    {
        public DateTime Date { get; set; }
        public string Computer { get; set; } = "";
        public string Device { get; set; } = "";
        public string OldVersion { get; set; } = "";
        public string NewVersion { get; set; } = "";
        public string Source { get; set; } = "";
        public string Result { get; set; } = "";
        public bool Success { get; set; }

        public string DateText => Date.ToString("dd/MM/yyyy HH:mm");
        public string VersionLine => (string.IsNullOrEmpty(OldVersion) ? "aucun pilote" : OldVersion) + "  →  " + NewVersion;
        public string SubLine => Computer + " · " + Source;
    }

    public class BackupEntry
    {
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public DateTime Date { get; set; }
        public int InfCount { get; set; }
        public long SizeBytes { get; set; }

        public string DateText => Date.ToString("dd/MM/yyyy HH:mm");
        public string Details => InfCount + " pilote(s) · " + Format.Size(SizeBytes);
    }

    public class InfoRow
    {
        public string Label { get; set; } = "";
        public string Value { get; set; } = "";
        public InfoRow(string label, string value) { Label = label; Value = value ?? ""; }
    }

    public class InfoSection
    {
        public string Title { get; set; } = "";
        public List<InfoRow> Rows { get; set; } = new List<InfoRow>();
    }

    public class GpuInfo
    {
        public string Name = "";
        public string DriverVersion = "";
        public DateTime? DriverDate;
        public string PnpDeviceId = "";
    }

    public class DiskInfo
    {
        public string Model = "";
        public long SizeBytes;
        public string Interface = "";
        public string MediaType = "";
    }

    public class RamStick
    {
        public long CapacityBytes;
        public string Speed = "";
        public string Manufacturer = "";
        public string PartNumber = "";
    }

    /// <summary>Photo du matériel et du système.</summary>
    public class SystemInfo
    {
        public string ComputerName = "";
        public string OsName = "";
        public string OsVersion = "";
        public string OsBuild = "";
        public string OsArch = "";
        public string PcManufacturer = "";
        public string PcModel = "";
        public bool IsLaptop;
        public string Cpu = "";
        public string CpuManufacturer = "";
        public long RamBytes;
        public List<RamStick> RamSticks = new List<RamStick>();
        public string BoardManufacturer = "";
        public string BoardProduct = "";
        public string BiosVersion = "";
        public DateTime? BiosDate;
        public List<GpuInfo> Gpus = new List<GpuInfo>();
        public List<DiskInfo> Disks = new List<DiskInfo>();

        public bool IsAmdCpu => CpuManufacturer.IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0
                                || Cpu.IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0;

        public bool IsIntelCpu => CpuManufacturer.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0
                                  || Cpu.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    public class InstallOutcome
    {
        public bool Success;
        public bool RebootRequired;
        public string Message = "";
    }

    public class OperationResult
    {
        public bool Ok;
        public string Message = "";
        public string Path = "";

        public static OperationResult Success(string msg, string path = "") => new OperationResult { Ok = true, Message = msg, Path = path };
        public static OperationResult Fail(string msg) => new OperationResult { Ok = false, Message = msg };
    }
}
