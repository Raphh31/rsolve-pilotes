using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace RsolvePilotes.Services
{
    /// <summary>Familles de périphériques qu'on peut réparer d'un clic.</summary>
    public enum DeviceKind { Son, Reseau, Bluetooth, Affichage, Camera, Saisie, Tout }

    /// <summary>
    /// Règles « pures » de la réparation de périphériques (sans accès à Windows), testées dans tests/Logique :
    /// à quelle famille appartient un périphérique, que veut dire son code d'erreur, quel paquet de pilote
    /// (.inf) le prend vraiment en charge.
    /// </summary>
    public static class DeviceRules
    {
        static readonly string[] Empty = new string[0];

        public static string Label(DeviceKind k)
        {
            switch (k)
            {
                case DeviceKind.Son: return "Son";
                case DeviceKind.Reseau: return "Wi-Fi et réseau";
                case DeviceKind.Bluetooth: return "Bluetooth";
                case DeviceKind.Affichage: return "Carte graphique";
                case DeviceKind.Camera: return "Webcam";
                case DeviceKind.Saisie: return "Clavier et pavé tactile";
                default: return "Tous les périphériques";
            }
        }

        static bool Starts(IEnumerable<string> ids, params string[] prefixes)
            => ids.Any(i => prefixes.Any(p => (i ?? "").StartsWith(p, StringComparison.OrdinalIgnoreCase)));

        /// <summary>Périphérique branché sur un bus physique (pas une carte virtuelle, un VPN, Hyper-V…).</summary>
        public static bool IsPhysical(string[] hardwareIds)
            => Starts(hardwareIds ?? Empty, @"PCI\", @"USB\", @"SD\", @"ACPI\", @"HDAUDIO\", @"INTELAUDIO\", @"HID\", @"BTH\", @"SDIO\", @"UEFI\");

        /// <summary>
        /// Bus internes : un appareil de ces bus ne se débranche pas. S'il n'est plus détecté,
        /// c'est qu'il a « disparu » (pilote du contrôleur, BIOS, panne), pas qu'on l'a retiré.
        /// </summary>
        public static bool IsInternal(string[] hardwareIds)
            => Starts(hardwareIds ?? Empty, @"PCI\", @"HDAUDIO\", @"INTELAUDIO\", @"ACPI\", @"SD\", @"SDIO\");

        /// <summary>
        /// Maillon de la chaîne du son : puce son (HDAUDIO), contrôleur audio PCI (classe 0401 / 0403),
        /// Intel Smart Sound (INTELAUDIO, SST), traitements audio (APO) et sorties. Ces pilotes sont souvent
        /// propres au fabricant du PC : un pilote générique ou d'un autre fabricant peut couper le son.
        /// </summary>
        public static bool IsAudio(string pnpClass, string[] ids, string name)
        {
            var c = (pnpClass ?? "").ToUpperInvariant();
            ids = ids ?? Empty;
            if (c == "MEDIA" || c == "AUDIOENDPOINT" || c == "AUDIOPROCESSINGOBJECT") return true;
            if (Starts(ids, @"HDAUDIO\", @"INTELAUDIO\")) return true;
            if (ids.Any(i => Regex.IsMatch(i ?? "", @"^PCI\\.*CC_040[13]", RegexOptions.IgnoreCase))) return true;
            var n = name ?? "";
            if ((c == "SYSTEM" || c == "EXTENSION" || c == "SOFTWARECOMPONENT")
                && Regex.IsMatch(n, @"Smart Sound|\bSST\b|\baudio\b|\bson\b", RegexOptions.IgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// Raison de ne pas cocher d'office une mise à jour de pilote (et de ne jamais l'installer en automatique),
        /// ou null si elle est sans risque. Règle de technicien : on ne change pas un pilote qui marche quand
        /// un mauvais choix peut couper le son, empêcher Windows de démarrer ou abîmer le BIOS.
        /// deviceWorks : le matériel a déjà un pilote (sinon il faut bien lui en trouver un).
        /// optional : Windows Update la range dans « Mises à jour facultatives » (Windows ne l'installe pas seul).
        /// </summary>
        public static string UpdateCaution(string pnpClass, string[] ids, string name, bool deviceWorks, bool optional)
        {
            var c = (pnpClass ?? "").ToUpperInvariant();
            if (c == "FIRMWARE")
                return "Mise à jour du BIOS ou d'un firmware : à faire seule, PC branché sur secteur, jamais avec d'autres pilotes.";
            if (!deviceWorks) return null;
            if (IsAudio(c, ids, name))
                return "Pilote son : le son marche, on n'y touche pas (un autre pilote peut le couper). À installer seulement si le son pose problème.";
            if (c == "HDC" || c == "SCSIADAPTER")
                return "Contrôleur de disque : un mauvais pilote peut empêcher Windows de démarrer. Celui en place suffit.";
            if (c == "DISPLAY")
                return "Carte graphique : passe plutôt par le logiciel du fabricant (AMD, NVIDIA, Intel), vérifié plus bas.";
            if (optional)
                return "Facultatif : Windows ne l'installe pas tout seul. Utile seulement si ce matériel pose problème.";
            return null;
        }

        /// <summary>
        /// Classes que le Catalogue Microsoft ne doit pas proposer pour un matériel qui marche : ses paquets sont
        /// cherchés par puce (VEN/DEV), donc souvent faits pour un autre modèle de PC. Pour le son, le stockage,
        /// le chipset ou le BIOS, c'est là que ça casse.
        /// </summary>
        public static bool CatalogSkips(string pnpClass, string[] ids, string name)
        {
            var c = (pnpClass ?? "").ToUpperInvariant();
            if (c == "FIRMWARE" || c == "HDC" || c == "SCSIADAPTER" || c == "SYSTEM" || c == "DISPLAY"
                || c == "EXTENSION" || c == "SOFTWARECOMPONENT" || c == "AUDIOPROCESSINGOBJECT") return true;
            return IsAudio(c, ids, name);
        }

        /// <summary>
        /// Le périphérique va-t-il moins bien après l'installation d'un pilote ? Retourne la raison, ou null.
        /// activeOutputs : sorties son actives (haut-parleurs, casque…) avant et après, -1 si inconnu.
        /// </summary>
        public static string WorseAfterInstall(bool presentBefore, int problemBefore, bool presentAfter, int problemAfter,
            int activeOutputsBefore, int activeOutputsAfter, bool rebootPending)
        {
            if (presentBefore && !presentAfter) return "le périphérique a disparu";
            // 14 : « redémarrage nécessaire », normal juste après une installation
            if (problemBefore == 0 && problemAfter != 0 && problemAfter != 14) return "le périphérique est en erreur (" + ProblemText(problemAfter) + ")";
            if (!rebootPending && activeOutputsBefore > 0 && activeOutputsAfter == 0) return "plus aucune sortie son active";
            return null;
        }

        /// <summary>Nom d'un paquet de pilote publié (oem12.inf, hdaudio.inf) : un nom de fichier seul, sans chemin.</summary>
        public static bool IsPublishedInfName(string name)
            => Regex.IsMatch(name ?? "", @"^[A-Za-z0-9_\-]+(\.[A-Za-z0-9_\-]+)*\.inf$", RegexOptions.IgnoreCase) && !(name ?? "").Contains("..");

        /// <summary>Le périphérique fait-il partie de la famille demandée ?</summary>
        public static bool IsKind(DeviceKind kind, string pnpClass, string[] hardwareIds, string[] compatibleIds, string name)
        {
            var c = (pnpClass ?? "").ToUpperInvariant();
            var hw = hardwareIds ?? Empty;
            var all = hw.Concat(compatibleIds ?? Empty).ToArray();
            switch (kind)
            {
                case DeviceKind.Son:
                    // Les sorties (haut-parleurs, casque) sont des appareils logiciels : on garde le matériel
                    return IsAudio(c, all, name) && c != "AUDIOENDPOINT" && !Starts(hw, @"SWD\", @"ROOT\");
                case DeviceKind.Reseau:
                    return c == "NET" && IsPhysical(hw) && !Starts(hw, @"BTH\");
                case DeviceKind.Bluetooth:
                    // La puce Bluetooth seulement (pas chaque appareil appairé)
                    return c == "BLUETOOTH" && Starts(hw, @"USB\", @"PCI\", @"SD\", @"ACPI\", @"UART\");
                case DeviceKind.Affichage:
                    return c == "DISPLAY";
                case DeviceKind.Camera:
                    return (c == "CAMERA" || c == "IMAGE") && IsPhysical(hw);
                case DeviceKind.Saisie:
                    // Clavier et pavé tactile intégrés (ACPI, I2C) : pas les souris USB branchées un jour
                    return (c == "KEYBOARD" || c == "MOUSE" || c == "HIDCLASS") && Starts(hw, @"ACPI\", @"HID\");
                default:
                    return IsPhysical(hw);
            }
        }

        // ---------- Codes d'erreur du Gestionnaire de périphériques ----------

        public static string ProblemText(int code)
        {
            switch (code)
            {
                case 0: return "Fonctionne";
                case 1: return "Mal configuré (pilote manquant)";
                case 3: return "Pilote abîmé ou mémoire insuffisante";
                case 10: return "Ne démarre pas (code 10)";
                case 12: return "Ressources en conflit (code 12)";
                case 14: return "Redémarrage nécessaire (code 14)";
                case 18: return "Pilote à réinstaller (code 18)";
                case 19: return "Configuration abîmée dans le registre (code 19)";
                case 21: return "En cours de retrait (code 21)";
                case 22: return "Désactivé (code 22)";
                case 24: return "Absent ou mal détecté (code 24)";
                case 28: return "Aucun pilote installé (code 28)";
                case 31: return "Pilote refusé par Windows (code 31)";
                case 32: return "Pilote désactivé au démarrage (code 32)";
                case 37: return "Le pilote ne se lance pas (code 37)";
                case 39: return "Pilote abîmé ou absent (code 39)";
                case 40: return "Configuration du pilote abîmée (code 40)";
                case 41: return "Pilote chargé mais matériel introuvable (code 41)";
                case 43: return "Arrêté par Windows après une erreur (code 43)";
                case 45: return "Non connecté";
                case 48: return "Pilote bloqué car incompatible (code 48)";
                case 52: return "Signature du pilote refusée (code 52)";
                default: return "En erreur (code " + code + ")";
            }
        }

        /// <summary>
        /// Peut-on désinstaller / changer le pilote de ce périphérique sans risque ? Jamais les contrôleurs de
        /// stockage, disques, processeurs ni les périphériques système (un port PCI Express retiré fait disparaître
        /// le disque branché derrière), sauf les contrôleurs audio de la classe Système.
        /// </summary>
        public static bool SafeToReinstall(string pnpClass, string[] ids, string name)
        {
            var c = (pnpClass ?? "").ToUpperInvariant();
            if (c == "HDC" || c == "SCSIADAPTER" || c == "DISKDRIVE" || c == "VOLUME" || c == "VOLUMESNAPSHOT"
                || c == "PROCESSOR" || c == "COMPUTER" || c == "FIRMWARE" || c == "USB" || c == "SECURITYDEVICES") return false;
            if (c == "SYSTEM") return IsAudio(c, ids, name);
            return true;
        }

        /// <summary>
        /// Identifiant qui désigne un matériel précis (fabricant + modèle), pas une classe générique
        /// (PCI\CC_0403, HDAUDIO\FUNC_01, *PNP0303) : on ne force un pilote que sur un identifiant précis.
        /// </summary>
        public static bool IsSpecificId(string id)
        {
            var s = id ?? "";
            if (Regex.IsMatch(s, @"VEN_|VID_", RegexOptions.IgnoreCase)) return true;
            if (Regex.IsMatch(s, @"^(ACPI\\|\*)", RegexOptions.IgnoreCase) && !Regex.IsMatch(s, @"PNP[0-9A-F]{4}$", RegexOptions.IgnoreCase)) return true;
            return false;
        }

        /// <summary>Pas de pilote du tout : il faut en trouver un.</summary>
        public static bool NeedsDriver(int code) => code == 1 || code == 28;

        /// <summary>Pilote présent mais qui ne marche pas : désinstaller l'appareil et le redétecter règle souvent le problème.</summary>
        public static bool ReinstallHelps(int code)
            => code == 3 || code == 10 || code == 18 || code == 19 || code == 24 || code == 31 || code == 37
               || code == 39 || code == 40 || code == 41 || code == 43;

        /// <summary>Le pilote lui-même est en cause (refusé, bloqué, plante) : revenir à la version d'avant peut aider.</summary>
        public static bool RollbackHelps(int code)
            => code == 10 || code == 31 || code == 37 || code == 39 || code == 43 || code == 48 || code == 52;

        // ---------- Identifiants matériels et paquets .inf ----------

        /// <summary>
        /// Formes d'un identifiant matériel, de la plus précise à la plus générale :
        /// HDAUDIO\FUNC_01&amp;VEN_10EC&amp;DEV_0256&amp;SUBSYS_10280A1F&amp;REV_1000
        /// → …&amp;SUBSYS_10280A1F → HDAUDIO\FUNC_01&amp;VEN_10EC&amp;DEV_0256.
        /// </summary>
        public static List<string> IdForms(string id)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(id)) return list;
            var full = id.Trim();
            list.Add(full);
            var noRev = Regex.Replace(full, @"&REV_[0-9A-Z]+", "", RegexOptions.IgnoreCase);
            if (!list.Contains(noRev, StringComparer.OrdinalIgnoreCase)) list.Add(noRev);
            var noSubsys = Regex.Replace(noRev, @"&SUBSYS_[0-9A-Z]+", "", RegexOptions.IgnoreCase);
            if (!list.Contains(noSubsys, StringComparer.OrdinalIgnoreCase)) list.Add(noSubsys);
            return list;
        }

        /// <summary>
        /// Vrai si le texte d'un .inf déclare exactement cet identifiant (et pas seulement le début
        /// d'un identifiant plus long, comme …DEV_0256 dans …DEV_0256&amp;SUBSYS_xxxx d'un autre PC).
        /// </summary>
        public static bool InfDeclares(string infText, string id)
        {
            if (string.IsNullOrEmpty(infText) || string.IsNullOrEmpty(id)) return false;
            return Regex.IsMatch(infText, @"(?<![\w\\&])" + Regex.Escape(id) + @"(?![\w&])", RegexOptions.IgnoreCase);
        }

        /// <summary>
        /// Tous les identifiants matériels cités dans un .inf (en majuscules), lus en une passe :
        /// tout ce qui contient une barre « \ » (HDAUDIO\FUNC_01&amp;…, PCI\VEN_…, USB\VID_…, ACPI\…) et les « *PNP0303 ».
        /// </summary>
        public static HashSet<string> InfIds(string infText)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Regex.Matches(infText ?? "", @"[^\s,;=""%\[\]]+\\[^\s,;=""%\[\]]+|\*[A-Za-z0-9]{4,}"))
                set.Add(m.Value.Trim().TrimEnd(')'));
            return set;
        }

        /// <summary>
        /// Identifiant du périphérique pris en charge par un paquet (.inf), le plus précis d'abord, ou null.
        /// requireSubsys : pour le son, le paquet doit viser ce modèle de PC (SUBSYS) quand le périphérique en a un ;
        /// sinon un pilote Realtek prévu pour un autre fabricant pourrait s'installer et couper le son.
        /// </summary>
        public static string InfMatch(ISet<string> infIds, IEnumerable<string> deviceIds, bool requireSubsys)
        {
            var ids = (deviceIds ?? Empty).Where(i => !string.IsNullOrWhiteSpace(i)).ToList();
            var hasSubsys = ids.Any(i => i.IndexOf("SUBSYS_", StringComparison.OrdinalIgnoreCase) >= 0);
            foreach (var f in ids.SelectMany(IdForms).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (requireSubsys && hasSubsys && f.IndexOf("SUBSYS_", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (infIds.Contains(f)) return f;
            }
            return null;
        }

        public static string InfMatch(string infText, IEnumerable<string> deviceIds, bool requireSubsys)
            => InfMatch(InfIds(infText), deviceIds, requireSubsys);

        /// <summary>Contrôleur audio (Intel Smart Sound, contrôleur High Definition Audio) : la puce son en dépend.</summary>
        public static bool IsAudioController(string[] hardwareIds, string[] compatibleIds)
        {
            var hw = hardwareIds ?? Empty;
            var all = hw.Concat(compatibleIds ?? Empty);
            if (Starts(hw, @"INTELAUDIO\CTLR", @"INTELAUDIO\DSP")) return true;
            return Starts(hw, @"PCI\") && all.Any(i => Regex.IsMatch(i ?? "", @"CC_040[13]", RegexOptions.IgnoreCase));
        }

        /// <summary>Puce son (codec Realtek, Conexant…) ou carte son USB : ce qui fait vraiment sortir le son.</summary>
        public static bool IsAudioOutput(string[] hardwareIds)
            => Starts(hardwareIds ?? Empty, @"HDAUDIO\FUNC_01", @"INTELAUDIO\FUNC", @"USB\");

        /// <summary>Date et version déclarées par un .inf (« DriverVer = 05/12/2023,6.0.9573.1 »).</summary>
        public static (DateTime? date, string version) ParseDriverVer(string infText)
        {
            var m = Regex.Match(infText ?? "", @"^\s*DriverVer\s*=\s*([0-9]{1,2}/[0-9]{1,2}/[0-9]{4})\s*(?:,\s*([0-9][0-9.]*))?", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            if (!m.Success) return (null, "");
            DateTime? date = null;
            if (DateTime.TryParseExact(m.Groups[1].Value, new[] { "MM/dd/yyyy", "M/d/yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) date = d;
            return (date, m.Groups[2].Value.Trim().TrimEnd('.'));
        }

        /// <summary>Fabricant du pilote (« Provider = %Realtek% » résolu avec la section [Strings]).</summary>
        public static string ParseProvider(string infText)
        {
            var m = Regex.Match(infText ?? "", @"^\s*Provider\s*=\s*(.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            if (!m.Success) return "";
            var v = m.Groups[1].Value.Trim().Trim('"');
            var token = Regex.Match(v, @"^%([^%]+)%$");
            if (token.Success)
            {
                var s = Regex.Match(infText, @"^\s*" + Regex.Escape(token.Groups[1].Value) + @"\s*=\s*""?([^""\r\n]+)""?", RegexOptions.IgnoreCase | RegexOptions.Multiline);
                v = s.Success ? s.Groups[1].Value.Trim() : token.Groups[1].Value;
            }
            return v;
        }

        /// <summary>
        /// Paquet à remettre parmi ceux encore présents sur le PC : si le pilote actuel est celui de Windows
        /// (générique), le plus récent des paquets de fabricant ; sinon, le plus récent des paquets plus anciens
        /// que l'actuel. Null s'il n'y a rien de mieux à proposer.
        /// </summary>
        public static T PickPrevious<T>(IEnumerable<T> candidates, Func<T, string> versionOf, Func<T, string> infOf, string currentInf, string currentVersion)
        {
            var cur = ParseVersion(currentVersion);
            var currentIsWindows = string.IsNullOrEmpty(currentInf) || !currentInf.StartsWith("oem", StringComparison.OrdinalIgnoreCase);
            var list = (candidates ?? Enumerable.Empty<T>())
                .Where(c => !string.Equals(infOf(c), currentInf, StringComparison.OrdinalIgnoreCase))
                .Select(c => (c, v: ParseVersion(versionOf(c))))
                .Where(x => x.v != null)
                .Where(x => currentIsWindows || cur == null || x.v < cur)
                .OrderByDescending(x => x.v)
                .ToList();
            return list.Count > 0 ? list[0].c : default(T);
        }

        public static Version ParseVersion(string text)
        {
            var m = Regex.Match(text ?? "", @"\d+(\.\d+){1,3}");
            return m.Success && Version.TryParse(m.Value, out var v) ? v : null;
        }

        /// <summary>
        /// Identifiant « de base » pour reconnaître le même matériel sous deux entrées (ancienne entrée fantôme
        /// et nouvelle entrée après une réinstallation) : premier identifiant sans la révision.
        /// </summary>
        public static string BaseId(string[] hardwareIds)
        {
            var first = (hardwareIds ?? Empty).FirstOrDefault(i => !string.IsNullOrWhiteSpace(i));
            return first == null ? "" : Regex.Replace(first.Trim(), @"&REV_[0-9A-Z]+", "", RegexOptions.IgnoreCase).ToUpperInvariant();
        }
    }
}
