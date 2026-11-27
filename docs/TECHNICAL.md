# GpxManager — notes techniques

## Détails de fonctionnement

- **Instance unique** : double-cliquer sur un `.gpx` l'ouvre dans la fenêtre déjà ouverte (Mutex + Named Pipe).
- **Dénivelé** : lissage par moyenne glissante pour neutraliser le bruit GPS.
- **Simplifier** : algorithme de Ramer-Douglas-Peucker, curseur à 4 niveaux (1 / 3 / 10 / 20 m), appliqué à toutes
  les traces du fichier, réversible.
- **Épurer** : supprime les balises `extensions`, `geotracker` et `metadata` superflues.
- Lit les fichiers GPX malformés (préfixes de namespace non déclarés).
- Flèches de direction sur les traces, avec une densité adaptée au zoom.

## Technologies

- **WPF** / .NET 8
- **CommunityToolkit.Mvvm** 8.4.2 (générateurs de source MVVM)
- **Mapsui** 5.1 + **Mapsui.Nts** (carte interactive)
- Mutex + Named Pipe (instance unique et IPC)

## Compilation

Prérequis : .NET 8 SDK, Windows.

```
dotnet build GpxManager.csproj -c Release
```

## Construire l'installateur (mainteneurs)

Nécessite [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`) en plus du SDK
.NET 8.

```
.\installer\build-installer.ps1 -Version 1.1.0
```

Ceci publie un build self-contained (le Runtime .NET n'a pas besoin d'être installé sur la machine cible) et
l'assemble dans `publish-installer\GpxManager-Setup-<version>.exe`.
