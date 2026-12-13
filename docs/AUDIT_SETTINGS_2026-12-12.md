# PeekDows · Réglages du 12 décembre 2026

`GATE: OPEN 32 (rounds used up)`

## Résultat

L’écran **Window layout** permet de comparer quatre dispositions, de tester les bords de la grille et de modifier les séparations du mode Custom. Une simulation ne touche pas aux fenêtres. Un message indique quand l’enregistrement va relancer le rangement. La commande **Preview on desktop** utilise les paramètres enregistrés.

Les neuf rubriques utilisent la barre latérale et partagent le même brouillon. **Ctrl+K** cherche une rubrique par son nom, son contenu ou des termes français courants. **Ctrl+S** enregistre les modifications. L’interface reste en anglais avec un guide en français, comme dans la version précédente. Le mode sombre est le seul thème proposé. Les fenêtres de fichiers et de confirmation fournies par Windows restent soumises au système.

## Audit et corrections

| Problème | Correction et preuve |
|---|---|
| Une règle pour Notes ne correspondait pas à notes.exe dans l’éditeur. | Normalisation identique à celle des règles natives pour identifier, déplacer et retirer une épingle. Test Node avec et sans extension. |
| Une modification externe restait en attente après le retour manuel à l’état initial. | Réappliquer le dernier état reçu dès que le brouillon est propre et que la sauvegarde est terminée. Test Node. |
| Une annulation manuelle pendant la sauvegarde pouvait réactiver les commandes de disposition trop tôt. | Les profils, le transfert, l’aperçu et le changement de fenêtre restent indisponibles pendant la transaction. Test Node. |
| Une erreur de détection pouvait laisser l’écran en attente sans nouvelle requête. | Le pont C# retourne une erreur explicite. L’interface permet une nouvelle tentative et évite les requêtes concurrentes. Tests C# et Node. |
| La durée du son dépendait du défilement de deux éléments parfois masqués. | Deux sélecteurs conservent les heures et les minutes indépendamment de la visibilité, y compris pendant une sauvegarde. Test Node. |
| Le guide du geste menait à la mauvaise rubrique. L’onglet Beta était vide. | Liens directs vers Focus gesture et Sounds. Suppression de l’onglet vide. Tests du guide et de WebView2. |
| Les dimensions personnalisées étaient en lecture seule dans la page. | Édition de 20 à 80 %, validation de la transaction entière, conservation du mode et rangement unique après changement effectif. Tests C#, Node et WebView2. |
| Une ressource essentielle manquante pouvait donner une fenêtre vide. | Vérification des fichiers, remontée des échecs de navigation et recours à la fenêtre WinForms de secours. Relecture du code, absence de WebView2 non simulée. |
| Le bouton Overlay manquait de place et le focus clavier était peu visible. | Largeur du bouton adaptée au texte, contour de focus, maintien du clavier dans la confirmation et retour en haut à chaque changement de rubrique. Contrôles de largeur et captures. |

## Validation

- 1 069 tests .NET en Release et 34 tests Node réussis. Les tests natifs optionnels sont inclus dans le décompte .NET mais leurs scénarios ne s’exécutent que si leurs variables sont activées. Le parcours Settings a été activé séparément.
- [Parcours WebView2](../tests/PeekDows.Tests/SettingsWebViewJourneyTests.cs) avec la vraie fenêtre, un contrôleur simulé et un fichier temporaire. Les neuf rubriques tiennent à 740 et 1 040 pixels de largeur sans défilement horizontal du contenu. Tests de l’aperçu, d’une séparation à 64 %, de la persistance, de l’annulation, de la recherche et du guide. Aucun raccourci Windows réel modifié par ce parcours.
- Les empreintes du fichier des réglages et du raccourci de démarrage n’ont pas changé lors de la relance de la version Debug. La copie des huit ressources a été vérifiée. Aucune nouvelle installation.
- Avertissements de compilation MSB3277 sur WindowsBase et CS0067 dans les doubles de test. Le programme Debug démarre et les tests WebView2 passent sur cet ordinateur.
- À vérifier sur d’autres machines, particulièrement avec deux écrans à des échelles différentes, un lecteur d’écran, d’anciennes versions du moteur WebView2, des applications tierces lentes et des dialogues Windows natifs. Ces essais ciblés ne garantissent pas l’absence de défauts.

```powershell
dotnet test tests/PeekDows.Tests -c Release -m:1
node --test tests/*.test.cjs
$env:PEEKDOWS_SETTINGS_JOURNEY = '1'
dotnet test tests/PeekDows.Tests -c Release --no-build --filter "FullyQualifiedName~SettingsWebViewJourneyTests" --logger "console;verbosity=detailed"
Remove-Item Env:PEEKDOWS_SETTINGS_JOURNEY
```

## Contrôles visuels

Le skill design-taste-frontend a été adapté à une fenêtre de préférences logicielle. L’action principale est Save changes. Les commandes portent des verbes courts et chaque description indique l’effet du choix. Fond graphite, accent bleu pour les sélections, Segoe UI, icône fournie par PeekDows. Les interactions du bureau miniature et de la distance du geste expliquent les réglages. Aucun effet WebGL, mouvement continu ou contenu distant.

Le contrôle Chromium de la page locale à 1 440 et 390 px affiche zéro échec de performance, zéro requête cassée et un décalage visuel cumulé de 0. À 1 440 px, le transfert total compressé atteint 76,2 Kio dont 41,7 Kio pour les images. Les deux avertissements signalent une charge du processeur élevée (65 à 77 %). Ces chiffres ne mesurent pas le démarrage de WebView2. Des captures de la page ont également été prises à 1 024, 820 et 768 px.

Le contrôle de cohérence du skill reste ouvert après trois passages. Aucun résultat masqué ni exemption. Les deux défauts de focus signalés au premier passage ont disparu. Le contrôle final signale les superpositions délibérées des fenêtres et les conventions propres à une page publique, dont la présence d’une introduction plein écran, l’alignement du menu latéral, le nombre de commandes et la barre de sauvegarde. La recherche a un nom accessible et un texte indicatif, sans libellé visible permanent. À 390 px le panneau défile au-dessus du pied fixe. Cette taille reste inférieure au minimum normal de la fenêtre Windows. Le contrôle compte aussi 11 avertissements, notamment sur les intitulés, les alignements et les métadonnées. Le contrôle initial du texte relevait des phrases de longueur similaire, conservées pour faciliter le balayage des réglages.

<details>
<summary>32 signalements finaux du contrôle de cohérence</summary>

```text
  FAIL spill            div#layoutmode > button.seg.choice:nth-of-type(1) > span.mini.Grid > i:nth-of-type(1)  [1440, 390]
  FAIL spill            div#layoutmode > button.seg.choice:nth-of-type(1) > span.mini.Grid > i:nth-of-type(3)  [1440, 390]
  FAIL spill            button#slotC  [1440, 390]
  FAIL spill            button#slotC > b  [1440, 390]
  FAIL spill            button#slotD  [1440, 390]
  FAIL spill            button#slotD > b  [1440, 390]
  FAIL spill            button#slotA  [1440, 390]
  FAIL spill            button#slotA > b  [1440, 390]
  FAIL button-styles    (one screen)  [1440, 390]
  FAIL button-styles    (the page)  [1440, 390]
  FAIL copy-actions     button#importLayout "Import"  [1440, 390]
  FAIL off-grid         div#settings > aside > div.brand > img "img: peekdows.svg"  [1440]
  FAIL off-grid         div#settings > aside > div.search "Ctrl K"  [1440]
  FAIL off-grid         div#settings > aside > nav > button.navitem.active "Window layout"  [1440]
  FAIL off-grid         div#settings > aside > div.brand "PeekDows"  [1440]
  FAIL off-grid         span#statusFoot "Preview only"  [1440]
  FAIL field-label      input#find  [1440]
  FAIL moment-none      (the page)  [1440]
  FAIL hero-screen      section#page-layout "Window layoutChoose how windows share ea"  [1440]
  FAIL hero-screen      div#settings > div.workspace > footer "Changes saved Discard Save changes"  [1440]
  FAIL section-height   div#settings > div.workspace > footer "Changes saved Discard Save changes"  [1440]
  FAIL one-section      div#settings > div.workspace > footer "Changes saved Discard Save changes"  [1440]
  FAIL one-heading      section#page-layout > h2 "Layout mode"  [1440]
  FAIL container-edges  section#page-layout "Window layoutChoose how windows share ea"  [1440]
  FAIL container-edges  a.skip "Skip to settings"  [1440]
  FAIL container-edges  div#settings "PeekDows Ctrl K Preferences Window layou"  [1440]
  FAIL container-edges  button#saveBtn "Save changes"  [1440]
  FAIL container-edges  div#presetCard > h2 "Window size"  [1440]
  FAIL row-lines        button#saveBtn "Save changes"  [1440]
  FAIL split-pair       section#page-layout > div.studio "Window size Smaller windows leave more r"  [1440]
  FAIL overlap-text     div#settings > div.workspace > footer "Discard Save changes"  [390]
  FAIL container        page  [1440, 390]
```

</details>

## Ressources graphiques

Les deux images sont des illustrations originales créées avec l’outil intégré ImageGen et optimisées en WebP. Le bureau miniature ne contient aucune capture des applications de l’utilisateur. Les trois formes d’onde sont calculées à partir des fichiers WAV fournis, avec 36 intervalles par son.

[Fond de bureau](../src/PeekDows.App/wwwroot/images/wave.webp)

> Create one original premium desktop wallpaper asset, 16:9 wide landscape, full bleed edge to edge. Saturated deep cobalt blue and luminous icy sky-blue silk-like sweeping abstract curves, dark navy near-black folds, ultrafine matte grain, a bright thin white-blue rim along a single flowing ridge, very tactile folded translucent glass sculpture viewed in close-up. Elegant understated high contrast, in the spirit of art-directed luxury operating system wallpaper. A wide diagonal wave starts at lower left dips in center then arcs up on the right third behind a second dark wave. Keep the left third quieter and dark blue. Silky, dimensional and clean, readable even in a tiny desktop thumbnail. No computer, no screen frames, no windows, no icons, no UI, no logos, no words or typography, no watermarks, no violet, no border. Only the artwork itself.

[Photographie illustrative](../src/PeekDows.App/wwwroot/images/summit.webp)

> A single edge-to-edge cinematic panoramic color photograph as a sample image in a tiny photo viewer in a desktop settings UI. Dramatic alpine mountain peaks above a moody deep blue alpine lake, a winding S-shaped misty white river far below, golden orange sunlight hitting a jagged central mountain, soft tangerine evening glow on wispy clouds in pale light-blue sky, dark teal forest silhouettes, rich cool cobalt shadows. Bold clean silhouette legible at 160 pixels. The sunlit summit is centered in both dimensions. Wide 2:1 landscape orientation, photorealistic outdoor editorial photography, no human, no text, no watermark, no frame, no UI.
