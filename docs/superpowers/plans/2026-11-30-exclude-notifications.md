# Notification Exclusion Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Objectif**

Laisser Windows et les applications gérer la taille et la position de leurs notifications. Leur apparition ou disparition ne doit pas réarranger les autres fenêtres.

**Architecture**

Lire les styles Win32 pendant la découverte. Appliquer la même règle lors de la classification et au moment d’une écriture différée, car la fenêtre peut avoir disparu ou changé depuis sa découverte.

**Technologies**

.NET 10, Win32, xUnit.

---

## 1. Exclure les notifications dès la découverte

- [x] Ajouter les cas ci-dessous dans `tests/PeekDows.Tests/WindowDiscoveryServiceTests.cs`. Utiliser une fenêtre principale de 800 × 600 et un bandeau de 440 × 280 du même processus, avec la même classe et le même titre. Vérifier la présence du bandeau entre deux lectures de la fenêtre principale.

  ```csharp
  var service = CreateService([main], [main, notification], [main]);
  service.Refresh(_classifier);
  for (var i = 0; i < 2; i++)
  {
      var diff = service.Refresh(_classifier);
      Assert.Equal(main.Hwnd, Assert.Single(diff.Current).Hwnd);
      Assert.Empty(diff.Added);
      Assert.Empty(diff.Removed);
      Assert.Equal(AutoArrangeDecision.NoOp, new AutoArrangeDecisionEngine().Decide(
          diff, isEnabled: true, isAutoArrange: true, isPaused: false,
          isAlreadyArranging: false, arrangeAfterWindowCloses: true));
  }
  ```

- [x] Ajouter dans `tests/PeekDows.Tests/WindowClassifierTests.cs` des cas Win32 pour un hôte système au titre localisé, un bandeau non activable, une popup fixe flottante avec style outil ou translucide, et des contre-exemples de la même taille. Couvrir le focus directionnel, le mode « toujours au premier plan », les dialogues et les fenêtres explicitement visibles dans la barre des tâches.

  ```csharp
  Assert.Equal(eligible, _classifier.IsEligible(window));
  Assert.Equal(eligible, _classifier.IsEligibleForDirectionalFocus(window));
  ```

- [x] Lancer `dotnet test PeekDows.slnx --no-restore -m:1 --filter "FullyQualifiedName~Notification"`. Les tests de régression ont donné six échecs attendus avant le filtre. Restaurer les dépendances si nécessaire avec `dotnet msbuild PeekDows.slnx -t:Restore -m:1`.
- [x] Ajouter `WindowStyle` et `ExtendedWindowStyle` à `src/PeekDows.Core/Models/RawWindowInfo.cs`. Lire les deux via `GetWindowLongW` dans `src/PeekDows.Core/Win32/NativeMethods.cs`, et renseigner les champs dans `src/PeekDows.Core/Services/WindowDiscoveryService.cs`. Accepter zéro si l’appel ne signale aucune erreur. Ignorer la capture si une lecture échoue.

  ```csharp
  if (!NativeMethods.TryGetWindowStyles(hwnd, out uint style, out uint extendedStyle))
      return true; // Continuer EnumWindows.
  ```

- [x] Ajouter la règle dans `src/PeekDows.Core/Services/WindowClassifier.cs`. Centraliser les classes système déjà exclues (`Windows.UI.Core.CoreWindow`, `Windows.UI.Composition.DesktopWindowContentBridge`, `NotifyIconOverflowWindow`) et ajouter `tooltips_class32`. Réutiliser la règle dans `IsSystemWindow`, déjà partagé par l’arrangement, l’aperçu et le focus directionnel. Garder les classes système dans `IsIgnoredClass`.

  ```csharp
  private static bool IsNotificationSurface(string className, uint style, uint extendedStyle)
  {
      if (NotificationClasses.Contains(className)) return true;
      if ((extendedStyle & NativeMethods.WS_EX_APPWINDOW) != 0) return false;
      if ((extendedStyle & NativeMethods.WS_EX_NOACTIVATE) != 0) return true;

      return (style & NativeMethods.WS_POPUP) != 0
          && (style & NativeMethods.WS_CAPTION) != NativeMethods.WS_CAPTION
          && (style & NativeMethods.WS_THICKFRAME) == 0
          && (extendedStyle & NativeMethods.WS_EX_TOPMOST) != 0
          && (extendedStyle & (NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_LAYERED)) != 0;
  }
  ```

La règle utilise la classe Win32 et les styles. Elle fonctionne aussi pour les bandeaux assez grands pour franchir le seuil d’arrangement. Les bandeaux tiers qui déclarent les mêmes styles qu’une fenêtre ordinaire restent indiscernables.

## 2. Revalider les cibles avant les écritures

- [x] Dans `src/PeekDows.Core/Services/WindowClassifier.cs`, ajouter un contrôle pour un handle Win32 courant.

  ```csharp
  public static bool CanArrangeNativeWindow(IntPtr hwnd)
  {
      var className = new System.Text.StringBuilder(256);
      return NativeMethods.GetClassName(hwnd, className, className.Capacity) != 0
          && NativeMethods.TryGetWindowStyles(hwnd, out uint style, out uint extendedStyle)
          && !IsNotificationSurface(className.ToString(), style, extendedStyle);
  }
  ```

- [x] Dans `src/PeekDows.Core/Services/WindowPlacementService.cs`, injecter ce contrôle dans les constructeurs de production. Le rappeler après la sonde de réactivité si celle-ci est utilisée. Quand le contrôle échoue, laisser le placement en échec sans restaurer, redimensionner, maximiser ni démarrer d’animation.

  ```csharp
  if (_isResponsive is not null && !_canArrangeWindow(placement.Hwnd))
  {
      failed++;
      var msg = $"Window is no longer eligible for placement: hwnd={placement.Hwnd}, slot={placement.SlotId}";
      errors.Add(msg);
      _logger?.Warn(msg);
      return false;
  }
  ```

- [x] Dans `src/PeekDows.App/Animation/WindowAnimationService.cs`, appeler `CanArrangeWindow` au démarrage, à chaque tick et lors du placement immédiat de fin. Conserver le contrat de `IsWindow` pour les implémentations existantes de l’interface. Vérifier le tick final et le placement immédiat dans `tests/PeekDows.Tests/WindowAnimationServiceTests.cs`.

  ```csharp
  // IWindowAnimationApi
  bool CanArrangeWindow(IntPtr hwnd) => IsWindow(hwnd);
  // Win32AnimationApi
  public bool CanArrangeWindow(IntPtr hwnd) => WindowClassifier.CanArrangeNativeWindow(hwnd);
  ```

- [x] Dans `src/PeekDows.Core/Services/ArrangeHistoryService.cs`, revalider après le contrôle du PID, du thread et de la classe, avant d’annuler l’animation et d’appeler `SetWindowPlacement`. Dans `src/PeekDows.App/PeekDowsAppContext.LayoutFeatures.cs`, revalider après la mesure de la déviation, avant le repli de zone personnalisée.

  ```csharp
  if (!WindowClassifier.CanArrangeNativeWindow(hwnd))
      continue;
  ```

- [x] Dans `tests/PeekDows.Tests/WindowPlacementServiceTests.cs`, simuler une fenêtre qui devient inéligible durant la sonde. Préparer un placement de restauration et vérifier que ni la restauration ni le positionneur ne sont appelés.

  ```csharp
  Assert.Equal(1, result.FailedCount);
  Assert.Empty(result.ChangedHwnds);
  Assert.Empty(fake.Calls);
  Assert.Equal(0, restoreCalls);
  ```

## 3. Vérifier

- [x] Exécuter `dotnet test PeekDows.slnx --no-restore -m:1`, `node --test tests/*.test.cjs` et `git diff --check`. Résultat de la suite complète de cette branche, 1 025 tests .NET et 28 tests Node réussis.
- [x] Vérifier le raccordement Win32 avec une fenêtre de test privée créée sans l’afficher dans `tests/PeekDows.Tests/WindowClassifierTests.cs`. Couvrir le cas d’un style étendu nul valide, celui d’une popup non activable, et celui d’un handle détruit ou nul.
- [ ] Pour la recette interactive, déclencher un toast Windows et un bandeau tiers de plus de 250 × 180. Comparer leur taille et leur position pendant un arrangement manuel, automatique et animé. Vérifier que fermer les bandeaux ne déclenche aucun réarrangement et que les fenêtres principales restent arrangeables. Cette recette nécessite des notifications réelles. Les tests automatisés s’exécutent sans Playwright ni contrôle du bureau.
