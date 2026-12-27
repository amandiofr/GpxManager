# GpxManager

[![ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/amandiofr)

Voir vos traces GPS sur une carte et les nettoyer, sur Windows.

<p>
<img src="screenshots/map.png" width="900" alt="Une randonnée sur la carte, avec ses statistiques et les pelotes GPS détectées">
</p>

*Une trace de démonstration autour du Mont Sainte-Odile.*

## Installation

1. Ouvrez la page de téléchargement : [cliquez ici](https://github.com/amandiofr/GpxManager/releases/latest).
2. Sous **Assets** (cliquez sur le mot pour déplier la liste), téléchargez le fichier `GpxManager-Setup-…exe`.
3. Double-cliquez dessus et suivez l'assistant (Suivant → Suivant → Installer).
   Pas besoin d'être administrateur, rien d'autre à installer.
4. GpxManager se lance à la fin. Vous le retrouverez ensuite dans le menu Démarrer.

Si Windows affiche « Windows a protégé votre ordinateur », cliquez sur **Informations complémentaires**,
puis **Exécuter quand même**. Ce message apparaît parce que l'application n'est pas signée.

Pour désinstaller : Paramètres Windows > **Applications**.

## Utilisation

- **Ouvrir des traces** : bouton **Ouvrir GPX**, glisser-déposer des fichiers sur la fenêtre, ou double-clic sur un
  fichier `.gpx`. Chaque fichier s'ouvre dans un onglet, et les fichiers ouverts sont rouverts au démarrage suivant.
- **Voir** : la carte (fond Carte, Topo ou Satellite) montre les traces en rouge, la trace choisie en bleu.
  Clic droit maintenu pour déplacer la carte, molette pour zoomer.
- **Statistiques** : cliquez sur une trace dans la liste pour voir sa distance, sa durée, son dénivelé,
  ses altitudes et ses heures de départ et d'arrivée.

## Nettoyer une trace

| Outil | Ce qu'il fait |
|-------|---------------|
| ✂ Diviser | Cliquez sur la carte pour couper la trace à cet endroit |
| ▱ Gommer | Tracez un rectangle pour effacer les points qui sont dedans |
| 🧶 Pelotes | Montre les amas de points erratiques (quand le GPS « tourne en rond » pendant une pause) |
| Simplifier | Allège la trace en enlevant les points inutiles ; on peut revenir en arrière |
| Épurer | Enlève du fichier les informations superflues ajoutées par certaines applications GPS |

Avec un clic droit sur une trace, ou un double-clic, vous pouvez aussi la renommer, la copier dans un autre
fichier, la supprimer ou la joindre à une autre. Les traces se réordonnent par glisser-déposer, et **Joindre tout**
fusionne toutes les traces ouvertes dans un nouveau fichier.

**Cacher un endroit** (votre domicile par exemple) : utilisez **Gommer**, qui agit sur toutes les traces du fichier.
Supprimer une trace laisse les autres telles quelles.

À chaque enregistrement, la version précédente du fichier est gardée à côté, dans un fichier `.bak`. Elle contient
encore les points que vous venez de gommer : ne la partagez pas.

## Raccourcis

| Raccourci | Action |
|-----------|--------|
| `Ctrl+O` | Ouvrir un fichier GPX |
| Glisser-déposer | Ouvrir un ou plusieurs fichiers |

## Licence

GNU GPL v3 : vous pouvez utiliser, modifier et partager librement ce logiciel, à condition que ce que vous
partagez reste libre et ouvert, sous la même licence. Texte complet : [cliquez ici](LICENSE).

## Pour les développeurs

Fonctionnement détaillé, technologies et compilation : [cliquez ici](docs/TECHNICAL.md).
