# PeekDows Audit Fixes Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Corriger les 16 bugs relevés sur PeekDows 0.2.1 et vérifier chaque changement par le parcours qui l’a révélé.

**Architecture:** La sauvegarde WebView2 prépare un brouillon indépendant et déclenche les effets Windows après validation et écriture. Le rangement et le focus partagent les zones du moteur. Chaque lot peut être validé et commité séparément, dans l’ordre ci-dessous.

**Tech Stack:** .NET 10, C#, WinForms, Win32, WebView2, JavaScript, xUnit, Node.js et Inno Setup 6.

---

## Périmètre et références

Base auditée · `96301b3`. Les résultats de référence sont **902 tests .NET et 12 tests JavaScript**. Exécuter depuis la racine sous Windows. Si VSTest ne peut joindre son processus de test, autoriser la boucle locale avant de relancer la suite. Les recettes natives utilisent une VM ou un compte de test avec deux écrans, deux bureaux virtuels, WebView2 et quelques fenêtres nommées pour le test. Conserver `Alt+Tab` natif et tester les installations avec le raccourci de démarrage activé et désactivé.

| Lot | Bugs de l’audit |
| --- | --- |
| 1. Sauvegarde cohérente | 1, 5 |
| 2. Brouillons et audio WebView2 | 2, 7, 11 |
| 3. Focus dans chaque disposition | 3 |
| 4. Placement, aperçu et annulation | 4, 8, 9, 10 |
| 5. Installation | 6 |
| 6. Confidentialité et réglages | 12, 13, 14, 15, 16 |

## Lot 1 · Appliquer les réglages avant tout rangement — bugs 1 et 5

**Fichiers.** `src/PeekDows.App/Settings/SettingsBridge.cs` orchestre le brouillon. `src/PeekDows.App/Settings/SettingsBridge.Beta.cs`, `src/PeekDows.App/Settings/SettingsBridge.Hotkeys.cs` et `src/PeekDows.App/Settings/SettingsBridge.Ignored.cs` alimentent la copie. `src/PeekDows.Core/Models/AppSettings.cs` expose la copie et `src/PeekDows.App/Tray/IPeekDowsController.cs` expose le commit. Créer `src/PeekDows.App/PeekDowsAppContext.Settings.cs` pour publier les réglages et `src/PeekDows.App/Settings/SettingsCommitter.cs` pour la transaction testable. Étendre `src/PeekDows.App/Startup/IStartupService.cs` et `src/PeekDows.App/Startup/StartupService.cs` pour restaurer le raccourci exact. Créer `tests/PeekDows.Tests/SettingsCommitterTests.cs`. Adapter `tests/PeekDows.Tests/SettingsBridgeTests.cs`, `tests/PeekDows.Tests/SettingsBridgeBetaTests.cs`, `tests/PeekDows.Tests/SettingsBridgeIgnoredTests.cs`, `tests/PeekDows.Tests/SettingsBridgeHotkeysTests.cs`, `tests/PeekDows.Tests/RepositionMaximizedWindowsToggleTests.cs` et `tests/PeekDows.Tests/AppRuleBridgeTests.cs` selon leurs assertions existantes. Recenser les implémentations avec `rg -n 'IPeekDowsController' src tests -g '*.cs'`. Ajouter la signature aux doubles en lecture seule qui n’appellent jamais Apply (`AutoArrangeServiceTests`, `SettingsBridgeWindowsTests`) et faire échouer explicitement tout appel inattendu à leur méthode de commit.

- [ ] Ajouter dans `SettingsBridgeTests` les quatre scénarios suivants. Avec le faux contrôleur enregistré par le test, capturer l’état reçu au moment du rangement et la réponse JSON. Injecter pour l’écriture un chemin qui désigne un dossier existant. Tester aussi un conflit de raccourcis dans le même brouillon qu’une bascule fonctionnelle. Le faux doit enregistrer les appels à la commande de commit. Pour prouver la transaction et le rollback, exécuter le vrai chemin utilisé par le contrôleur avec un `Action<AppSettings>` injecté pointant sur `SettingsService.Save` et des doubles uniquement pour les effets système. Le faux ne doit pas réimplémenter la logique dont on vérifie l’ordre.

```text
{preset:"Medium",layoutMode:"Halves",appRules:[{process:"notes.exe",action:"ignore"}]}
  -> exactement 1 rangement qui voit Halves, Medium et l’exclusion notes.exe
{enabled:false,preset:"Large"}
  -> aucune fenêtre rangée, Enabled=false dans le JSON et en mémoire
{enabled:false} avec destination d’écriture invalide
  -> applied/ok=false/settings-write-failed, Enabled=true en mémoire, aucun effet
{animate:false,hotkeys:{arrangeNow:"Ctrl+Alt+F9"}} avec F9 pris
  -> applied/ok=false/hotkey-conflict, animation et anciens raccourcis inchangés
```

- [ ] Lancer `dotnet test tests/PeekDows.Tests/PeekDows.Tests.csproj -m:1 --filter "FullyQualifiedName~SettingsBridge|FullyQualifiedName~SettingsCommitter|FullyQualifiedName~StartupService|FullyQualifiedName~AppRuleBridge|FullyQualifiedName~RepositionMaximizedWindowsToggle"`. Attendu avant correction · double rangement, rangement avec exclusion absente ou exception disque.
- [ ] Introduire le contrat `bool TryCommitSettings(AppSettings next, out string error)`. Construire `next` à partir du dernier `CurrentSettings` dans `ApplyDraft`. Remplacer les appels à `Toggle…` et `Set…` du pont par des affectations sur `next`. Garder les normalisations existantes et les champs partiels. Valider les deux raccourcis éditables via `HotkeyParser.TryParse`, comparer avec `AreEquivalent` et conserver les autres entrées de `Hotkeys`. Les tests qui assertent les appels aux anciens setters doivent vérifier le résultat persistant et les effets, avec un seul commit par message.

```csharp
// AppSettings.cs
public AppSettings CopyForSettingsEdit()
{
    var copy = (AppSettings)MemberwiseClone();
    copy.IgnoredProcesses = new List<string>(IgnoredProcesses);
    copy.IgnoredClasses = new List<string>(IgnoredClasses);
    copy.Hotkeys = new Dictionary<string, string>(Hotkeys, Hotkeys.Comparer);
    copy.AppRules = AppRules.Select(rule => new AppRule
    {
        Process = rule.Process, Action = rule.Action, Slot = rule.Slot
    }).ToList();
    // Les profils et CustomZones ne sont édités que par le dialogue natif.
    return copy;
}

// SettingsBridge.cs, après avoir préparé et validé next
return _controller.TryCommitSettings(next, out var error)
    ? Applied(ok: true, error: null)
    : Applied(ok: false, error: error);
```

- [ ] Dans `TryCommitSettings`, comparer à `previous = _settings`. Utiliser `_hotkeyService.TryUpdateGestures(changes, out error, Persist)` pour annuler les inscriptions si `Persist` échoue. Dans `Persist`, synchroniser seulement le démarrage dont la valeur a changé via `IStartupService.SetEnabled`, en capturant les octets du `.lnk` exact via `byte[]? CaptureShortcut()` avant toute suppression ou création. `null` désigne l’absence vérifiée. En cas d’échec, `void RestoreShortcut(byte[]? content)` restaure ces octets ou supprime le raccourci créé par cette tentative. Le callback `Persist` doit relancer l’exception après le rollback du `.lnk` afin que `TryUpdateGestures` restaure les anciens raccourcis. Intercepter cette exception à l’extérieur, renvoyer `startup-update-failed` ou `settings-write-failed` selon l’étape et journaliser chaque échec de rollback. Écrire via `_settingsService.Save(next)` une seule fois.
- [ ] Câbler ce chemin dans `SettingsCommitter` et le faire appeler par le contrôleur. Le test transmet des doubles des opérations Win32 et une écriture réelle. `publish` exécute la transition en mémoire et ses effets après succès. Journaliser les échecs de services après écriture en conservant les préférences persistées.

```csharp
internal delegate bool RegisterSettingsHotkeys(
    IReadOnlyDictionary<string, string> changes, out string error, Action commit);

internal static bool TryCommit(
    AppSettings previous, AppSettings next, IReadOnlyDictionary<string, string> changes,
    IStartupService startup, RegisterSettingsHotkeys register,
    Action<AppSettings> save, Action<AppSettings> publish, Action<Exception> log,
    out string error)
{
    string failure = "startup-update-failed";
    try
    {
        if (!register(changes, out error, Persist))
            return false;
    }
    catch (Exception ex)
    {
        log(ex);
        error = failure;
        return false;
    }

    publish(next);
    error = "";
    return true;

    void Persist()
    {
        bool startupChanged = previous.StartWithWindows != next.StartWithWindows;
        var original = startupChanged ? startup.CaptureShortcut() : null;
        try
        {
            if (startupChanged && !startup.SetEnabled(next.StartWithWindows))
                throw new IOException("Could not update the Startup shortcut.");
            failure = "settings-write-failed";
            save(next);
        }
        catch
        {
            if (startupChanged)
            {
                try { startup.RestoreShortcut(original); }
                catch (Exception rollbackError) { log(rollbackError); }
            }
            throw;
        }
    }
}
```

- [ ] Après succès, assigner `_settings = next` et appeler `OnSettingsChanged()` pour mettre à jour le classificateur avant Auto Arrange et avant tout rangement. Appliquer directement les transitions de services que réalisent les setters existants, sans appeler leurs variantes qui écrivent ou rangent. N’émettre les événements correspondants qu’après cohérence des services. Réarmer le son si l’activation ou la durée change. Un brouillon sans changement effectif ne déclenche aucun effet. Conserver l’unique fenêtre de réglages gérée par `TrayIconController._settingsWindow`. Dans `src/PeekDows.App/Tray/TrayIconController.cs`, initialiser le formulaire de secours depuis `_controller.CurrentSettings` au moment où il remplace l’hôte défaillant. Le formulaire de secours ouvert reste l’unique éditeur. Ajouter au lot un essai en mode de secours qui sauvegarde sans écraser la dernière configuration. Le seul point de rangement pour ce flux suit la publication du nouvel état.

```csharp
bool shouldArrange = previous.LayoutMode != next.LayoutMode
    || previous.WindowSizePreset != next.WindowSizePreset;
if (shouldArrange && next.Enabled && !IsPaused)
    ArrangeNow();
```

- [ ] Relancer la commande filtrée puis `node --test tests/*.test.cjs`. Attendu · tests verts, échec de sauvegarde affiché et brouillon conservé. Vérifier un Save qui change à la fois la disposition, les exclusions et un raccourci.
- [ ] Commit · `fix: apply settings before arranging windows`. Vérifier les fichiers indexés avec `git diff --cached --name-only` et `git diff --cached --check`.

## Lot 2 · Brouillons, audio et frontières WebView2 — bugs 2, 7 et 11

**Fichiers.** `src/PeekDows.App/wwwroot/app.js` gère une sauvegarde en cours et les mises à jour audio. `src/PeekDows.App/Settings/SettingsBridge.cs` et `src/PeekDows.App/Settings/SettingsBridge.Beta.cs` définissent les messages. `src/PeekDows.App/Settings/SettingsHostForm.cs` contrôle les origines et programme les dialogues. Tester dans `tests/settings-ui.test.cjs`, `tests/PeekDows.Tests/SettingsBridgeBetaTests.cs` et un nouveau `tests/PeekDows.Tests/SettingsWebViewOriginTests.cs`.

- [ ] Ajouter des tests qui démarrent depuis `adoptSnapshot({animate:true,autoArrange:false,userSounds:["custom.wav"]})` dans le harness JS. Éditer `animate` puis supprimer le son et contrôler `state.dirty` ainsi que `state.draft.animate`. Un second test clique Save, édite `autoArrange` et délivre la réponse de la première sauvegarde. Exécuter aussi l’échec Save, le double clic et le cas réentrant ci-dessous. Dans le harness, ajouter `classList` et `parentElement.classList` aux éléments simulés selon les événements testés.

```javascript
// Deux assertions après réception des réponses, chacune dans son propre scénario
assert.equal(state.draft.animate, false); // suppression audio avec brouillon
assert.equal(state.dirty, true);
assert.equal(state.draft.autoArrange, true); // modification après le clic Save
assert.equal($("saveBtn").disabled, false);
```

```javascript
test("a revert during Save survives an external change and the reply", () => {
  runInSettingsPage(`
    $("savedMsg").classList = { add() {}, remove() {} };
    adoptSnapshot({ animate: false });
    state.draft.animate = true;
    syncDirty();
    $("saveBtn").click();
    const request = sent.findLast(message => message.type === "apply");
    state.draft.animate = false;
    syncDirty();
    const deliver = data => window.chrome.webview.message({ data });
    deliver({ type: "externalChange", data: { animate: true } });
    deliver({ type: "applied", requestId: request.requestId, ok: true, data: { animate: true } });
    assert.equal(state.snapshot.animate, true);
    assert.equal(state.draft.animate, false);
    assert.equal(state.dirty, true);
  `);
});
```

- [ ] Ajouter une régression C# qui injecte une liste `Queue<Action>` pour `runDialog`. Après `HandleMessage("{\"type\":\"pickSoundFile\"}")`, vérifier que l’appel renvoie `null`, que le sélecteur n’a pas encore été appelé et qu’un seul travail a été mis en file. Exécuter ce travail, puis vérifier que `soundFile` contient la liste actualisée. Le cas annulation ne renvoie aucun message.
- [ ] Lancer `node --test tests/settings-ui.test.cjs` et `dotnet test tests/PeekDows.Tests/PeekDows.Tests.csproj -m:1 --filter "FullyQualifiedName~SettingsBridgeBeta|FullyQualifiedName~SettingsWebViewOrigin"`. Attendu avant correction · brouillon écrasé et appel audio synchrone.
- [ ] Réserver `applied` aux réponses Save et lui attacher un `requestId` croissant. Un seul Save est actif. Le handler `apply` retourne cet identifiant sur tous les chemins, y compris données absentes, désérialisation refusée et erreur inattendue. Vérifier le `ValueKind` de `type` et de `requestId` avant lecture. Le JS mémorise une copie détachée du brouillon, désactive Save et Cancel jusqu’à la réponse et laisse les champs éditables. `syncDirty()` respecte l’état occupé et communique `dirty || savePending` à l’hôte pour garder la confirmation via X ou Alt+F4. Une fermeture confirmée peut laisser se terminer le Save déjà envoyé et abandonne les seules modifications ultérieures. Reporter `settings` et `externalChange` tant que Save est actif, indépendamment de `dirty`. Les événements et les réponses utilisent un seul émetteur sur le thread WinForms et sont postés dans l’ordre. Le snapshot `applied` est construit après les événements générés par ce Save, il prend leur place. Les messages ultérieurs sont traités dans l’ordre normal. Sur échec, conserver le brouillon et le dernier état externe reporté pour un éventuel Cancel. Ignorer les réponses hors identifiant courant.

```javascript
// À l’envoi, après les gardes Save.
const sentDraft = JSON.parse(JSON.stringify(state.draft));
function differs(left, right) {
  return JSON.stringify(left) !== JSON.stringify(right);
}
const lateFields = EDITABLE_KEYS.filter(key => key !== "hotkeys"
  && differs(state.draft[key], sentDraft[key]));
const lateHotkeys = Object.fromEntries(Object.entries(state.draft.hotkeys ?? {})
  .filter(([name, value]) => value !== sentDraft.hotkeys?.[name]));
const lateValues = Object.fromEntries(lateFields.map(key => [key, state.draft[key]]));
// Dans adoptSnapshot, après state.draft = pick(data), avant le premier rendu.
Object.assign(state.draft, lateValues);
state.draft.hotkeys = { ...state.draft.hotkeys, ...lateHotkeys };
// Rendre depuis state.draft, puis syncDirty() sans transition intermédiaire clean.
```

- [ ] Pour `deleteSoundFile`, retourner `soundFile` avec `userSounds`, `deletedName` et `soundName` persistant. Mettre à jour uniquement ces données dans `snapshot` et `deferredSnapshot`. Remplacer dans `draft` la sélection si elle correspond au fichier supprimé, puis recalculer l’état modifié. Distinguer échec réel et annulation, afficher l’erreur audio dans Layout et conserver les autres champs. Faire remonter l’échec réel de `DeleteArrangeSoundFile` au pont avant toute remise à zéro du son sélectionné.
- [ ] Ajouter au pont un `Action<string>? postAsyncResponse`. Depuis `pickSoundFile`, appeler `_runDialog(() => …)` et envoyer le résultat via `postAsyncResponse` après fermeture du dialogue. Une variable `_soundPickerPending` verrouille l’ouverture jusqu’à la fin du callback. La réinitialiser dans `finally`, même en cas d’annulation. Dans l’hôte, utiliser `RunSettingsDialog` et le même circuit d’envoi contrôlé pour ce résultat. Avant toute lecture WebMessage ou émission vers la page, vérifier le document courant `core.Source` et, à la réception, `e.Source`. Toutes les sorties passent par le même garde, y compris `PostToPage`. Vérifier `e.Uri` dans `NavigationStarting`, annuler dans `FrameNavigationStarting` et traiter `NewWindowRequested` sans ouvrir de fenêtre. Comparer l’hôte à la constante `VirtualHost`. Bloquer les navigations principales hors document autorisé, les navigations de frames et les ouvertures secondaires. Laisser les ressources CSS, JS et images locales se charger normalement.

```csharp
internal static bool IsSettingsDocument(string? address)
{
    return Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.Equals(uri.Host, VirtualHost, StringComparison.OrdinalIgnoreCase)
        && uri.IsDefaultPort && uri.UserInfo.Length == 0
        && uri.AbsolutePath == "/index.html" && uri.Query.Length == 0;
}
```

- [ ] Tester `https://app.local/index.html`, un fragment, un autre schéma, hôte, port, chemin et un URI invalide avec la méthode ci-dessus. Relancer les deux suites filtrées. En WebView2, importer, annuler, supprimer un son en présence d’un brouillon, puis ouvrir et fermer Settings plusieurs fois. Attendu · page locale et assets chargés, aucun blocage, brouillon et focus préservés. [Modèle de threads WebView2](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/threading-model) · [Sécurité WebView2](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/security)
- [ ] Commit · `fix: preserve settings drafts and constrain WebView messages`. Vérifier `git diff --cached --check`.


## Lot 3 · Partager la géométrie avec le focus directionnel — bug 3

**Fichiers.** `src/PeekDows.Core/Services/LayoutEngine.cs` fournit les rectangles nommés. `src/PeekDows.Core/Services/DirectionalFocusLayoutSnapshotService.cs` et `src/PeekDows.Core/Services/DirectionalFocusRegistry.cs` emploient la même association zone-direction. `src/PeekDows.App/PeekDowsAppContext.cs` injecte `MonitorLayoutSettings.Resolve`. `src/PeekDows.App/Focus/DirectionalFocusService.cs` résout le geste, l’overlay et l’activation. Étendre `tests/PeekDows.Tests/DirectionalFocusLayoutSnapshotServiceTests.cs`, `tests/PeekDows.Tests/DirectionalFocusRegistryTests.cs` et `tests/PeekDows.Tests/DirectionalFocusServiceRebuildTests.cs`.

- [ ] Utiliser les faux moniteurs existants et les rectangles réellement produits par `LayoutEngine`. Vérifier 2 zones en Halves, 3 en Thirds, 2 en Custom simple et 3 en Custom scindé. Ajouter cette théorie à `DirectionalFocusLayoutSnapshotServiceTests`.

```csharp
[Theory]
[InlineData("Halves", false, 2)]
[InlineData("Thirds", false, 3)]
[InlineData("Custom", false, 2)]
[InlineData("Custom", true, 3)]
public void RebuildUsesTheResolvedLayout(string mode, bool split, int expectedCount)
{
    var engine = new LayoutEngine();
    var settings = new AppSettings();
    var zones = new CustomZoneLayout(SplitSecondary: split);
    var windows = Enumerable.Range(1, 3)
        .Select(id => Window((IntPtr)id, default)).ToArray();
    var rectangles = engine.CalculatePlacements(mode, windows, WorkArea, settings, zones)
        .ToDictionary(placement => placement.Hwnd, placement => placement.TargetRect);
    var snapshot = new DirectionalFocusLayoutSnapshotService(
        new SingleMonitorResolver(WorkArea), engine, hwnd => rectangles[hwnd],
        _ => true, _ => engine.GetSlotRects(mode, WorkArea, settings, zones));
    Assert.Equal(expectedCount, snapshot.BuildSlotMap(WorkArea, rectangles.Keys).Count);
}
```

Ensuite, Vérifier deux moniteurs de modes distincts, une fenêtre déplacée à la main, une fenêtre du bureau virtuel voisin et deux fenêtres empilées. La reconstruction doit sélectionner la fenêtre de tête admissible pour les piles.
- [ ] Lancer `dotnet test tests/PeekDows.Tests/PeekDows.Tests.csproj -m:1 --filter "FullyQualifiedName~DirectionalFocus|FullyQualifiedName~LayoutEngine|FullyQualifiedName~MultiMonitorLayoutService"`. Attendu avant correction · registre et reconstruction vides pour les modes hors Grid.
- [ ] Ajouter à `LayoutEngine` une table de rectangles `GetSlotRects(string? mode, Rect workArea, AppSettings settings, CustomZoneLayout? zones = null)`. Extraire à l’identique les formules Halves et Thirds, réutiliser `CalculateClassicPeekGridSlotRects` et `CalculateCustomZones`. Les méthodes de placement utilisent cette même table en conservant leurs ordres et identifiants actuels. Remplacer les correspondances Grid dupliquées par un seul mapper qui connaît le découpage Custom.

```csharp
// Cas à ajouter au switch de MapSlotId, après les huit identifiants Grid
"Left" or "Col1" or "Custom1" => DirectionalFocusSlot.MiddleLeft,
"Right" or "Col3" => DirectionalFocusSlot.MiddleRight,
"Col2" => DirectionalFocusSlot.TopCenter,
"Custom2" => customSplit ? DirectionalFocusSlot.TopRight : DirectionalFocusSlot.MiddleRight,
"Custom3" => DirectionalFocusSlot.BottomRight,
```

- [ ] Injecter dans le service de snapshot une fonction `Func<MonitorInfo, IReadOnlyDictionary<string, Rect>>` construite depuis `MonitorLayoutSettings.Resolve(_settings, monitor)` et le moteur. Garder le constructeur Grid utilisé par les tests existants. À l’inscription du plan, choisir le découpage d’après la table résolue, y compris si une zone est vide. Pour le snapshot et la validation d’un emplacement, utiliser les rectangles du mode et le même mapper. Comparer les rectangles visibles DWM lorsque disponibles, avec la tolérance actuelle en repli. Rejeter écran différent, fenêtre minimisée ou autre bureau. Pour une pile, prendre la fenêtre admissible la plus haute selon l’ordre Z, comme dans Cycle Zone Window. Passer cet ordre aussi à `UpdateFromPlacements` afin d’éviter que le dernier placement du plan gagne par écrasement du registre. Au démarrage de chaque geste, reconstruire les zones si elles ont pu changer, avant `NotifyGestureStarted` afin que l’overlay affiche la bonne cible dès son ouverture. Invalider le cache de focus après un changement de disposition, d’écran ou de bureau virtuel. Pendant une animation, conserver le plan valide et l’exemption déjà prévue. Tester une pile où le dernier placement est derrière, puis faire passer une autre fenêtre au premier plan sans ranger. Filtrer aussi les candidats selon la règle d’exclusion effective du profil, via le prédicat partagé du lot 6, à extraire dès ce lot.
- [ ] Pour Thirds, le haut et le bas doivent tous deux viser `Col2` si elle est occupée. Garder une seule entrée canonique dans l’overlay. Employer la même résolution pour le geste et l’indication visuelle, y compris pendant le mouvement. Vérifier que le geste dans une direction vide conserve les critères existants de repli.
- [ ] Relancer la commande filtrée puis faire la recette Windows avec des profils Grid et Thirds sur deux écrans. Vérifier l’overlay après changement de bureau, un mouvement dans chaque direction disponible et `Alt+Tab`. Attendu · nombre de zones cohérent et activation sur le bon écran.
- [ ] Commit · `fix: resolve directional focus for every layout`. Vérifier `git diff --cached --check`.

## Lot 4 · Protéger les fenêtres, l’historique et le rangement automatique — bugs 4, 8, 9 et 10

**Fichiers.** `src/PeekDows.Core/Models/PlacementResult.cs` distingue les placements acceptés des fenêtres qui ont pu changer. `src/PeekDows.Core/Services/WindowPlacementService.cs` contrôle et enregistre les opérations Win32. `src/PeekDows.App/PeekDowsAppContext.cs` et `src/PeekDows.App/PeekDowsAppContext.LayoutFeatures.cs` relient Undo, aperçu, notifications et repli Custom. `src/PeekDows.App/AutoArrange/AutoArrangeService.cs` suspend l’observation pendant la prévisualisation. Étendre `tests/PeekDows.Tests/WindowPlacementServiceTests.cs`, `tests/PeekDows.Tests/ArrangeHistoryServiceTests.cs`, `tests/PeekDows.Tests/AutoArrangeServiceTests.cs` et `tests/PeekDows.Tests/RepositionMaximizedWindowsToggleTests.cs`. Modifier aussi `src/PeekDows.Core/Services/IWindowAnimator.cs`, `src/PeekDows.App/Animation/WindowAnimationService.cs`, `tests/PeekDows.Tests/WindowAnimationServiceTests.cs`, `tests/PeekDows.Tests/DirectionalFocusServiceRebuildTests.cs` et `src/PeekDows.Core/Services/WindowDiscoveryService.cs`.

- [ ] Dans les tests de placement, injecter `isWindowMaximized: _ => true`, `isResponsive: _ => false` et un espion pour `showWindowAsync`. Exiger zéro appel de restauration. Dans un deuxième cas, laisser réussir la restauration et faire échouer le déplacement, puis vérifier `ChangedHwnds` et qu’Undo est disponible pour cette fenêtre. Dans un troisième, demander `Maximize` pour une fenêtre déjà maximisée et vérifier que son handle n’est ni modifié ni nouvellement revendiqué. En mode animé, vérifier un seul `SW_RESTORE`, Undo après restauration partielle, l’absence de mutation pour un rectangle déjà atteint et l’exécution de `MaximizeWindow` quand une fenêtre non maximisée occupe déjà la zone cible à un pixel près.
- [ ] Dans `AutoArrangeServiceTests`, injecter `Func<bool> isPreviewOpen`. Créer une référence A, ouvrir l’aperçu, remplacer les fenêtres par A+B et avancer `Tick`. Avant fermeture, le fournisseur de découverte ne doit pas être relu. Après fermeture, le premier `Tick` reprend la détection et déclenche une seule programmation. Tester aussi le cas où un délai était déjà armé lorsque l’aperçu s’ouvre.
- [ ] Lancer `dotnet test tests/PeekDows.Tests/PeekDows.Tests.csproj -m:1 --filter "FullyQualifiedName~WindowPlacementService|FullyQualifiedName~ArrangeHistoryService|FullyQualifiedName~WindowAnimationService|FullyQualifiedName~AutoArrangeService|FullyQualifiedName~RepositionMaximizedWindowsToggle"`. Attendu avant correction · demande de restauration émise sur une fenêtre bloquée, absence d’Undo après échec partiel et auto-rangement consommé par l’aperçu.
- [ ] Déplacer le contrôle de réactivité et de stabilité avant `SW_RESTORE`. Considérer une restauration refusée comme un échec de placement, sans enchaîner le repositionnement. Dès qu’un appel de restauration est accepté, enregistrer la possibilité de mutation, même si la suite échoue. Enregistrer également une animation démarrée ou un appel de déplacement ou de maximisation accepté. `WindowPlacementService` est le seul propriétaire du `SW_RESTORE`. Retirer le deuxième appel de `WindowAnimationService.Begin` et conserver la zone de travail comme rectangle de départ pour `RestoreAndReposition`. Changer le retour de `IWindowAnimator.Begin`, son implémentation et ses deux doubles en `AnimationStartResult`. `Declined` emprunte le chemin instantané, `Started` est une mutation potentielle, `NoChange` est un succès sans mutation de l’animateur. Un `SW_RESTORE` accepté reste une mutation même si l’animation renvoie `NoChange`. Le chemin `Maximize` ne contourne jamais la maximisation native pour la seule raison que les rectangles coïncident. Remplacer les assertions booléennes de `WindowAnimationServiceTests` par les statuts correspondants.

```csharp
// IWindowAnimator.cs
public enum AnimationStartResult { Declined, NoChange, Started }
// Begin conserve ses quatre paramètres et retourne AnimationStartResult.

// WindowAnimationService.Begin : après la lecture de from
if (kind != PlacementKind.Maximize && MaxComponentDeviation(from, targetRect) <= 1)
    return AnimationStartResult.NoChange;

// PlacementResult.cs
public IReadOnlyList<IntPtr> ChangedHwnds { get; init; } = Array.Empty<IntPtr>();

// PeekDowsAppContext.cs, après ApplyPlacements
_historyService.Commit(snapshot, result.ChangedHwnds);
var changed = result.ChangedHwnds.ToHashSet();
foreach (var placement in placements)
{
    if (placement.Kind == PlacementKind.Maximize &&
        changed.Contains(placement.Hwnd) && result.SucceededHwnds.Contains(placement.Hwnd))
        _loneWindowMaximizePolicy.NotifyMaximizedByPeekDows(placement.Hwnd);
    if (placement.Kind == PlacementKind.RestoreAndReposition && changed.Contains(placement.Hwnd))
        _loneWindowMaximizePolicy.NotifyRestoredByPeekDows(placement.Hwnd);
}
```

- [ ] Maintenir l’état `_isPreviewOpen` autour de `ExecuteArrangeCore(preview: true)`, après acquisition du verrou et jusqu’au `finally`, avec `false` pour un rangement normal. L’injecter dans Auto Arrange. Dans `Tick`, retourner avant `Refresh` si l’aperçu est ouvert. Dans le Tick du délai déjà armé, tester la même condition avant de désarmer le timer. Laisser le délai retenter après la fermeture, sauf si Auto Arrange a été arrêté ou mis en pause. Si l’aperçu a appliqué un placement, ajouter `WindowDiscoveryService.AdoptBaseline(WindowDiscoveryService source)` dans `src/PeekDows.Core/Services/WindowDiscoveryService.cs`. Copier `_knownWindows` depuis le fork validé avec `ToDictionary(entry => entry.Key, entry => entry.Value.Copy())`, puis appeler `AutoArrangeService.AcknowledgePreviewPlacement()` pour annuler le délai couvert par ce placement. Adopter exactement la référence validée afin qu’une fenêtre ouverte après la validation soit encore détectée au tick suivant. Un aperçu annulé, périmé ou sans placement accepté ne modifie ni la référence ni le délai. Ajouter ces trois cas au test, puis vérifier la fermeture d’une fenêtre pendant l’aperçu dans la recette Windows.
- [ ] Pour le repli Custom, invalider `_placementGeneration` à la pause, après une désactivation et lors d’un changement de mode, de profil, d’exclusions ou d’autorisation de repositionner une fenêtre maximisée. Relier `OnPauseStateChanged`, la publication de réglages du lot 1 et `LayoutPreferencesChanged` à cette invalidation. Utiliser les valeurs de génération capturées lors du placement. Revalider aussi le mode, l’écran, le processus, la visibilité et l’état réduit de la fenêtre juste avant `SetWindowPos`, en gardant les vérifications de position et de taille existantes.

```csharp
// Dans le Tick de vérification, après arrêt et disposition du timer
if (generation != _placementGeneration || IsPaused || !_settings.Enabled)
    return;
RunPlacementVerification(verifyTargets, verifyArrangeable, customMonitors);
```

- [ ] Relancer la suite filtrée. En VM, tester une cible lente maximisée, Undo juste après le rangement, et une fenêtre maximisée manuellement avec `AllowRepositionMaximizedWindows` activé puis désactivé. Ouvrir une fenêtre pendant l’aperçu, fermer l’aperçu et observer un seul rangement automatique. Passer en pause juste après un placement Custom contraint, puis reprendre, et vérifier que le repli périmé ne déménage pas la fenêtre.
- [ ] Commits · `fix: retain undo for partially changed windows` et `fix: preserve pending arrange work around previews`. Vérifier les changements indexés avant chaque commit.

## Lot 5 · Préserver le choix de démarrage pendant les mises à niveau — bug 6

**Fichiers.** `installer/PeekDows.iss` conditionne l’activation initiale. `src/PeekDows.App/Program.cs` protège les réglages déjà présents. `docs/installer.md` documente les cas neuf, mise à niveau et réinstallation.

- [ ] En VM, installer la version de référence, désactiver Start with Windows et observer l’absence du raccourci. Relancer le même installateur avec l’application fermée. Attendu avant correction · le raccourci est recréé et `StartWithWindows` repasse à `true`. Vérifier aussi le scénario silencieux.
- [ ] Déterminer la nature première installation ou mise à niveau avant que Setup écrive son entrée de désinstallation. Appliquer la condition aux deux lignes `--enable-startup` de `[Run]`, en gardant les conditions de lancement final. Le script utilise `PrivilegesRequired=lowest` et conserve son `AppId`. [Clé Uninstall et AppId](https://jrsoftware.org/inno-setup/documentation/topic_setup_appid.htm) · [Installation sans droits administrateur](https://jrsoftware.org/inno-setup/documentation/topic_admininstallmode.htm) Côté C#, vérifier l’existence de `settingsService.SettingsFilePath` avant le chargement et quitter le crochet si un fichier existe. Cela protège aussi les réglages d’une utilisation portable ou d’une réinstallation avec préférences conservées.

```pascal
var
  IsUpgrade: Boolean;

function InitializeSetup(): Boolean;
begin
  IsUpgrade := RegKeyExists(HKCU,
    'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8F2C4A1E-3B5D-4E6F-9A7C-1D2E3F405160}_is1');
  KillRunningApp;
  Result := True;
end;

function ShouldEnableStartupOnGuiInstall(): Boolean;
begin
  Result := (not IsUpgrade) and (not WizardSilent());
end;

function ShouldEnableStartupOnSilentInstall(): Boolean;
begin
  Result := (not IsUpgrade) and WizardSilent();
end;
```

```csharp
// Program.EnableStartupAndExit, avant Load()
var settingsService = new SettingsService();
if (System.IO.File.Exists(settingsService.SettingsFilePath))
    return;
var settings = settingsService.Load();
```

- [ ] Lancer `.\scripts\publish-windows.ps1` puis `ISCC.exe installer\PeekDows.iss`. Attendu · installateur valide dans `artifacts\installer\PeekDowsSetup-x64.exe`. Dans des instantanés de VM ou des comptes de test, contrôler `StartWithWindows` et l’existence/cible du `PeekDows.lnk` après une première installation, mise à niveau avec option off, mise à niveau avec option on, et réinstallation avec réglages existants. Faire les mises à niveau en mode graphique et `/VERYSILENT`. Comparer le reste du JSON avant et après.
- [ ] Mettre `docs/installer.md` à jour avec ces attentes. Commit · `fix: preserve startup preference during installer upgrades`. Vérifier `git diff --cached --check`.


## Lot 6 · Rendre les réglages exacts et discrets — bugs 12 à 16

**Fichiers.** Pour les journaux, modifier `src/PeekDows.App/PeekDowsAppContext.cs`, `src/PeekDows.App/Diagnostics/ForegroundWatchService.cs`, `src/PeekDows.App/Focus/DirectionalFocusService.cs`, `src/PeekDows.App/Focus/WindowActivationService.cs` et `src/PeekDows.Core/Services/MultiMonitorLayoutService.cs`. Pour les réglages, modifier `src/PeekDows.App/wwwroot/index.html`, `src/PeekDows.App/wwwroot/app.css`, `src/PeekDows.App/wwwroot/app.js`, `src/PeekDows.App/Settings/SettingsBridge.cs`, `src/PeekDows.App/Settings/WindowsSnapshotProvider.cs`, `src/PeekDows.App/PeekDowsAppContext.Windows.cs`, `src/PeekDows.App/PeekDowsAppContext.LayoutFeatures.cs` et `src/PeekDows.Core/Services/MonitorLayoutSettings.cs`. Étendre `tests/settings-ui.test.cjs` et `tests/PeekDows.Tests/SettingsBridgeWindowsTests.cs`, `tests/PeekDows.Tests/SettingsBridgeTests.cs` et `tests/PeekDows.Tests/MultiMonitorLayoutServiceTests.cs`.

- [ ] **Journaux.** En VM, ouvrir une fenêtre au titre fictif `PEEKDOWS_AUDIT_PRIVATE_1247`. Tester rangement, geste de focus et changement de langue clavier. Capturer uniquement les lignes produites pendant ce test. Le titre doit être absent après correction, avec les identifiants, le processus et les positions toujours disponibles. Retirer les interpolations et lectures de titre utilisées exclusivement par les logs. Garder les titres dans les listes et aperçus. Exemples de lignes de remplacement.

```csharp
sb.AppendLine($"  hwnd={w.Hwnd}, process={w.ProcessName}, class={w.ClassName}, rect={w.CurrentRect}, fg={w.IsForeground}");
_logger?.Info($"Activation step: target hwnd={hwnd}, pid={pid}");
```

- [ ] **Accessibilité.** Vérifier que chaque interrupteur présente un nom dans l’arbre d’accessibilité et un contour avec Tab, puis que la barre d’espace bascule l’état. Donner un `id` au texte visible de chacun des dix interrupteurs et utiliser `aria-labelledby` sur l’input. Associer la description par `aria-describedby` si elle est distincte. Tester Narrateur et le focus à 100 % ainsi qu’à 150 %. Le même motif s’applique à enabled, autoArrange, animate, startWithWindows, arrangeOnStartup, showTrayNotifications, directionalFocus, overlayShowIcons, allowRepositionMaximized et soundEnabled.

```html
<div class="t" id="enabled-name">Enable PeekDows</div>
<input type="checkbox" data-key="enabled" aria-labelledby="enabled-name">
```

```css
.switch input:focus-visible ~ .track {
  outline: 2px solid var(--accent);
  outline-offset: 3px;
}
```

- [ ] **Éligibilité par écran.** Ajouter un test avec deux écrans et deux fenêtres de `notes.exe`. Le défaut autorise ce processus. Le profil de gauche l’ignore. Exiger `eligible:false, reason:"ignored-by-profile"` pour la gauche et `eligible:true` pour la droite. Extraire de `MonitorLayoutSettings.Resolve` la décision sur les règles effectives afin de la partager entre `MultiMonitorLayoutService` et `WindowsSnapshotProvider`. Injecter une fonction `Func<RawWindowInfo, string?>` à `WindowsSnapshotProvider.Build`, exécutée uniquement après éligibilité de base. Dans `GetWindowsSnapshot`, résoudre le moniteur, appliquer le même critère `AllowRepositionMaximizedWindows`/`WasMaximizedByPeekDows` que le moteur et donner une raison explicite. Conserver `cap` comme troisième paramètre de `Build` et ajouter le nouveau callback après. Exposer sur chaque ligne un `bool HasProfileRule = false` avec une valeur stable pour les anciens tests. Le calcul partagé renvoie la règle effective avec sa provenance. Dans `renderWindowsRows`, respecter les décisions système et de profil. Une exclusion de `IgnoredProcesses` saisie dans le brouillon a toujours priorité. Un `ignore` global dans `AppRules` ne s’applique que sans règle de profil pour ce processus. Afficher « Ignored by display profile » si le profil exclut et « Check after Save » quand le brouillon retire une exclusion sans pouvoir décider la nouvelle éligibilité. Ajouter un test JS avec `AppRules=ignore notes.exe` et `HasProfileRule=true` sur une ligne que le profil autorise. La cellule doit afficher « Yes » dans ce cas et « Ignored » si le brouillon ajoute notes.exe à IgnoredProcesses.

```csharp
bool isBaseEligible = classifier.IsEligible(r);
string? reason = isBaseEligible ? placementReason?.Invoke(r) : ReasonFor(r, classifier);
// WindowsSnapshotProvider : transmettre Eligible = reason is null et Reason = reason ?? ""
```

- [ ] **Notifications.** Mapper le réglage au seul appel `NotifyCustomFallback` et vérifier deux placements identiques en VM, avec et sans notifications. Le traitement de placement et le résultat doivent être identiques. Si le test du repli de lot 4 expose une méthode de décision, vérifier aussi l’appel au faux notificateur.

```csharp
if (moved > 0 && _settings.ShowTrayNotifications)
    _trayController.NotifyCustomFallback(moved);
```

- [ ] **État Disabled.** Ajouter dans `SettingsBridgeTests` l’assertion `data.runtime.enabled == false` lorsque `CurrentSettings.Enabled == false`. Dans le test JS de pause, recevoir cette valeur alors que la pause est off, puis tester la priorité sur pause, la réactivation et le brouillon intact. Inclure `enabled` dans `RuntimeStatus()`. Traiter `data.runtime` comme l’état frais dans `adoptSnapshot` et supprimer la priorité de l’ancien cache dans `runtimeStatus ?? data.runtime`. L’ordre des messages est celui de l’émetteur WebView2 commun du lot 2. Les messages pause/résume ultérieurs actualisent l’état vivant sans toucher au brouillon. Tester exactement `Running` déjà en cache, puis un `applied.data.runtime.enabled=false` sans aucun message `runtimeStatus` externe. Les commandes de pause et d’aperçu doivent être cohérentes avec cet état.

```javascript
const enabled = runtime.enabled ?? state.snapshot?.enabled ?? true;
$("statusFoot").textContent = !enabled ? "Disabled" :
  runtime.isPaused ? (runtime.pauseDescription ?? "Paused") : "Running";
```

- [ ] Lancer `dotnet test tests/PeekDows.Tests/PeekDows.Tests.csproj -m:1 --filter "FullyQualifiedName~SettingsBridge|FullyQualifiedName~MultiMonitorLayoutService"` et `node --test tests/*.test.cjs`. Attendu · état, éligibilité et brouillon conformes. Répéter les parcours natifs clavier/Narrateur, confidentialité et notifications. Inscrire les résultats dans les sections correspondantes de `docs/MANUAL_TEST_CHECKLIST.md` si ses attentes ont changé.
- [ ] Commits · `fix: remove window titles from application logs` et `fix: make settings state and controls accurate`. Vérifier les changements indexés avant chaque commit.


## Commandes de commit

Exécuter uniquement le bloc du lot qui vient d’être testé. Si un fichier contient des changements d’un autre lot ou d’un autre contributeur, sélectionner les hunks du lot avec `git add -p -- <chemin>` au lieu de l’indexer en entier. Dans le lot 4, indexer les hunks de `PeekDowsAppContext.cs` relatifs à Undo avec le premier commit, puis ceux de l’aperçu et du repli avec le second. Pour les journaux, indexer séparément les seules lignes de traces du même fichier.

### Sauvegarde

```powershell
git add -- src/PeekDows.App/Settings/SettingsBridge.cs `
  src/PeekDows.App/Settings/SettingsBridge.Beta.cs `
  src/PeekDows.App/Settings/SettingsBridge.Hotkeys.cs `
  src/PeekDows.App/Settings/SettingsBridge.Ignored.cs `
  src/PeekDows.App/Settings/SettingsCommitter.cs `
  src/PeekDows.App/PeekDowsAppContext.Settings.cs `
  src/PeekDows.App/Tray/IPeekDowsController.cs `
  src/PeekDows.App/Tray/TrayIconController.cs `
  src/PeekDows.App/Startup/IStartupService.cs `
  src/PeekDows.App/Startup/StartupService.cs `
  src/PeekDows.Core/Models/AppSettings.cs `
  tests/PeekDows.Tests/SettingsBridgeTests.cs `
  tests/PeekDows.Tests/SettingsBridgeBetaTests.cs `
  tests/PeekDows.Tests/SettingsBridgeIgnoredTests.cs `
  tests/PeekDows.Tests/SettingsBridgeHotkeysTests.cs `
  tests/PeekDows.Tests/SettingsBridgeWindowsTests.cs `
  tests/PeekDows.Tests/SettingsCommitterTests.cs `
  tests/PeekDows.Tests/StartupServiceTests.cs `
  tests/PeekDows.Tests/AppRuleBridgeTests.cs `
  tests/PeekDows.Tests/AutoArrangeServiceTests.cs `
  tests/PeekDows.Tests/RepositionMaximizedWindowsToggleTests.cs
git diff --cached --name-only
git diff --cached --check
git commit -m "fix: apply settings before arranging windows"
```

### Brouillon et WebView2

```powershell
git add -- src/PeekDows.App/wwwroot/app.js `
  src/PeekDows.App/Settings/SettingsBridge.cs `
  src/PeekDows.App/Settings/SettingsBridge.Beta.cs `
  src/PeekDows.App/Settings/SettingsHostForm.cs `
  src/PeekDows.App/PeekDowsAppContext.cs `
  tests/settings-ui.test.cjs `
  tests/PeekDows.Tests/SettingsBridgeBetaTests.cs `
  tests/PeekDows.Tests/SettingsWebViewOriginTests.cs
git diff --cached --name-only
git diff --cached --check
git commit -m "fix: preserve settings drafts and constrain WebView messages"
```

### Focus

```powershell
git add -- src/PeekDows.Core/Services/LayoutEngine.cs `
  src/PeekDows.Core/Services/DirectionalFocusRegistry.cs `
  src/PeekDows.Core/Services/DirectionalFocusLayoutSnapshotService.cs `
  src/PeekDows.Core/Services/MonitorLayoutSettings.cs `
  src/PeekDows.App/PeekDowsAppContext.cs `
  src/PeekDows.App/Focus/DirectionalFocusService.cs `
  tests/PeekDows.Tests/DirectionalFocusRegistryTests.cs `
  tests/PeekDows.Tests/DirectionalFocusLayoutSnapshotServiceTests.cs `
  tests/PeekDows.Tests/DirectionalFocusServiceRebuildTests.cs
git diff --cached --name-only
git diff --cached --check
git commit -m "fix: resolve directional focus for every layout"
```

### Placement et Undo

```powershell
git add -- src/PeekDows.Core/Models/PlacementResult.cs `
  src/PeekDows.Core/Services/WindowPlacementService.cs `
  src/PeekDows.Core/Services/IWindowAnimator.cs `
  src/PeekDows.App/Animation/WindowAnimationService.cs `
  tests/PeekDows.Tests/WindowPlacementServiceTests.cs `
  tests/PeekDows.Tests/ArrangeHistoryServiceTests.cs `
  tests/PeekDows.Tests/WindowAnimationServiceTests.cs `
  tests/PeekDows.Tests/DirectionalFocusServiceRebuildTests.cs `
  tests/PeekDows.Tests/RepositionMaximizedWindowsToggleTests.cs
git add -p -- src/PeekDows.App/PeekDowsAppContext.cs
git diff --cached --name-only
git diff --cached --check
git commit -m "fix: retain undo for partially changed windows"
```

### Aperçu et repli

```powershell
git add -- src/PeekDows.Core/Services/WindowDiscoveryService.cs `
  src/PeekDows.App/AutoArrange/AutoArrangeService.cs `
  src/PeekDows.App/PeekDowsAppContext.LayoutFeatures.cs `
  src/PeekDows.App/PeekDowsAppContext.Settings.cs `
  tests/PeekDows.Tests/AutoArrangeServiceTests.cs
git add -p -- src/PeekDows.App/PeekDowsAppContext.cs
git diff --cached --name-only
git diff --cached --check
git commit -m "fix: preserve pending arrange work around previews"
```

### Installation

```powershell
git add -- installer/PeekDows.iss `
  src/PeekDows.App/Program.cs `
  docs/installer.md
git diff --cached --name-only
git diff --cached --check
git commit -m "fix: preserve startup preference during installer upgrades"
```

### Journaux

```powershell
git add -- src/PeekDows.App/Diagnostics/ForegroundWatchService.cs `
  src/PeekDows.App/Focus/DirectionalFocusService.cs `
  src/PeekDows.App/Focus/WindowActivationService.cs `
  src/PeekDows.Core/Services/MultiMonitorLayoutService.cs
git add -p -- src/PeekDows.App/PeekDowsAppContext.cs
git diff --cached --name-only
git diff --cached --check
git commit -m "fix: remove window titles from application logs"
```

### Réglages

```powershell
git add -- src/PeekDows.App/wwwroot/index.html `
  src/PeekDows.App/wwwroot/app.css `
  src/PeekDows.App/wwwroot/app.js `
  src/PeekDows.App/Settings/SettingsBridge.cs `
  src/PeekDows.App/Settings/WindowsSnapshotProvider.cs `
  src/PeekDows.App/PeekDowsAppContext.Windows.cs `
  src/PeekDows.App/PeekDowsAppContext.LayoutFeatures.cs `
  src/PeekDows.Core/Services/MonitorLayoutSettings.cs `
  tests/settings-ui.test.cjs `
  tests/PeekDows.Tests/SettingsBridgeWindowsTests.cs `
  tests/PeekDows.Tests/SettingsBridgeTests.cs `
  tests/PeekDows.Tests/MultiMonitorLayoutServiceTests.cs `
  docs/MANUAL_TEST_CHECKLIST.md
git diff --cached --name-only
git diff --cached --check
git commit -m "fix: make settings state and controls accurate"
```

## Recette finale

- [ ] Exécuter `dotnet test PeekDows.slnx -m:1`, `node --test tests/*.test.cjs` et `git diff --check`. Attendu · toutes les suites réussies et nouveaux cas réellement exécutés.
- [ ] Vérifier la recette Windows de chaque lot, dont deux écrans avec des facteurs d’échelle différents, la recette d’installation sur préférence on/off, les animations on/off et les essais WebView2. Reporter explicitement chaque essai natif qui reste à faire.
- [ ] Vérifier que chacun des 16 problèmes du tableau initial a une preuve de non-régression. Vérifier `git status --short --untracked-files=all` et `git log --oneline 96301b3..HEAD`. Confirmer que les commits contiennent seulement les fichiers des lots concernés.
