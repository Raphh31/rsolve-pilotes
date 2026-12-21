# Rsolve Pilotes

Gestionnaire de pilotes Windows perso, sans pub, sans abonnement, sans bridage.
Fait pour mon PC et pour le dépannage d'autres PC (Windows 7 SP1, 8.1, 10 et 11).

## Télécharger

Onglet **Releases** du repo : prendre `RsolvePilotes.exe` de la dernière version.
Chaque push sur `main` recompile l'exe automatiquement (GitHub Actions).

Au premier lancement sur un PC, Windows peut afficher « Windows a protégé votre ordinateur » :
l'exe n'est pas signé. *Informations complémentaires* puis *Exécuter quand même*.

## Ce que fait l'appli

| Fonction | Comment |
|---|---|
| Inventaire des pilotes installés | WMI `Win32_PnPSignedDriver` : version, date, ancienneté, signature (WHQL, Windows, signé, non signé) |
| Mises à jour officielles | API Windows Update (WUA), mêmes pilotes que « Mises à jour facultatives », tous WHQL, téléchargés en direct chez Microsoft |
| Catalogue Microsoft Update | Recherche par identifiant matériel (VEN/DEV, VID/PID) des versions publiées par les fabricants, filtrées selon la version de Windows, téléchargement du .cab et installation via pnputil |
| Protection anti-régression | Les pilotes proposés plus anciens que ceux installés sont signalés et décochés |
| Pilotes à risque jamais cochés d'office | Son, contrôleur de disque, carte graphique, BIOS et pilotes facultatifs d'un matériel qui marche : proposés avec la raison, jamais installés tout seuls, même en mode Auto. Un paquet du Catalogue n'est installé que s'il cite ce périphérique précis, et pour le son le modèle de PC exact |
| Contrôle après installation | Le périphérique est relu après chaque pilote. S'il a disparu, s'il est en erreur ou si le son n'a plus de sortie, le pilote d'avant est remis tout seul |
| Un périphérique a disparu ? | Plus de son, plus de Wi-Fi, Bluetooth absent : diagnostic en clair puis réparation en un clic (services, réactivation, nouvelle détection, réinstallation de l'appareil, pilote manquant en ligne, pilote d'avant encore sur le PC), arrêt dès que ça remarche |
| Carte graphique AMD | Compare la version installée à la dernière Adrenalin + lien direct vers la page de la carte |
| Carte graphique NVIDIA | Interroge le service de pilotes NVIDIA, compare et donne le lien de téléchargement direct |
| Intel, chipset, carte mère, BIOS | Liens directs vers la bonne page support (MSI, ASUS, Gigabyte, Dell, HP, Lenovo, Acer…), alerte si BIOS de plus de 2 ans |
| Mode Manuel / Auto | Manuel : tu coches et tu installes. Auto : après l'analyse, tout ce qui est compatible et sans risque s'installe seul |
| Sécurité avant installation | Point de restauration + sauvegarde des pilotes qui vont être remplacés |
| Sauvegardes | Sauvegarde complète, restauration, suppression |
| Rapport | Export HTML (sombre à l'écran, blanc à l'impression) + TXT, ouvert sans droits administrateur |
| Infos PC | Windows, CPU, RAM (barrettes), carte mère, BIOS, GPU, disques |

## Dossiers créés à côté de l'exe

Pratique sur clé USB, tout reste au même endroit :

- `Sauvegardes\` : pilotes exportés
- `Rapports\` : rapports HTML et TXT
- `Config\` : réglages et journal d'erreurs

Si l'emplacement n'est pas accessible en écriture, l'appli utilise `%LocalAppData%\Rsolve\Pilotes`.

## Compatibilité

- .NET Framework 4.8 (déjà présent sur Windows 10 et 11)
- Windows 7 SP1 / 8.1 : installer .NET Framework 4.8 si absent. La sauvegarde ciblée des pilotes demande Windows 10, le point de restauration marche partout.
- Windows 8.0 non supporté par .NET 4.8.

## Sources de données

- Windows Update Agent API (Microsoft, officiel)
- Catalogue Microsoft Update (catalog.update.microsoft.com)
- NVIDIA : service `AjaxDriverService` utilisé par la page de pilotes NVIDIA, table des GPU de [ZenitH-AT/nvidia-data](https://github.com/ZenitH-AT/nvidia-data)
- AMD : notes de version Adrenalin via [nunodxxd/AMD-Software-Adrenalin](https://github.com/nunodxxd/AMD-Software-Adrenalin) (miroir non officiel). Si le miroir s'arrête, l'appli garde le lien vers la page officielle AMD.

## Développement

Le moteur (`Services/`, `Models/`, `Infra/Security.cs`, `SignatureRules.cs`, `DesktopShell.cs`, `Helpers.cs`, `ReportStyle.cs`) est le même que celui de la Boîte à outils : il y est corrigé et testé, puis recopié ici.

Projet WPF en C#, `src/RsolvePilotes`. Compilation :

```
dotnet build src/RsolvePilotes/RsolvePilotes.csproj -c Release
```

Charte graphique : voir [`brand/DA-Rsolve.md`](brand/DA-Rsolve.md).

## Idées v2

- Pack hors ligne des pilotes réseau (Intel, Realtek, MediaTek) pour les PC sans connexion
- Nettoyage des vieux pilotes du DriverStore
- Installation silencieuse du pilote NVIDIA
