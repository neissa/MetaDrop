# MetaDrop

Outil Windows portable : glissez un fichier (photo, vidéo, Word, Excel, PDF...) dans la fenêtre et obtenez ses métadonnées : auteur, appareil, dates, géolocalisation (avec lien OpenStreetMap), miniature intégrée, plus toutes les balises non vides. Export en PDF.

Un seul `MetaDrop.exe`, [ExifTool](https://exiftool.org) est embarqué. Rien à installer, tout reste en local.

## Compiler

```
build.cmd
```

Télécharge ExifTool (zip officiel) puis compile `src/MetaDrop.cs` avec le `csc.exe` fourni par Windows (.NET Framework 4).

## Utiliser

Double-clic sur `MetaDrop.exe`, ou glissez des fichiers sur l'icône. Premier lancement : extraction d'ExifTool dans `%LOCALAPPDATA%\MetaDrop`. L'export PDF utilise Microsoft Edge.

Mode sans fenêtre : `MetaDrop.exe --report rapport.html fichier1 [fichier2...]`

## Licence

MIT pour le code de MetaDrop. ExifTool (Phil Harvey) garde sa propre licence (Perl Artistic / GPL).
