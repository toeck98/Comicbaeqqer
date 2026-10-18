# Plan 12 – Ablegen direkt in die Wurzel einer Freigabe erlauben

## Ausgangslage (Stand 18.10.2026)

* Ist als Zielordner einer Bibliothek die **Wurzel einer Freigabe** eingetragen (z. B. `Comics:/`), schlägt „In Bibliothek
  verschieben“ (und „In Bibliothek kopieren“, ganzer Ordner) für jede Datei fehl mit
  `The target folder 'Comics:/' is not accessible: the root directory itself cannot be modified`.
* Gewollt war ursprünglich (Plan 2 / `IFileAccessPolicy`): **Der Wurzelordner selbst** darf nicht gelöscht, umbenannt, verschoben oder
  ersetzt werden. **Sein Inhalt** (Dateien und Unterordner darin anlegen, ändern, löschen) ist dagegen erlaubt.
* Die Regel in `FileAccessPolicy.CheckCore` ist richtig: Sie verbietet `Write`/`Create`/`Delete` **auf den Pfad der Wurzel selbst**.
  Für Pfade *in* der Wurzel greift sie nicht.
* **Ursache:** Mehrere Aufrufer prüfen den **Zielordner** mit `FileAccessKind.Create`, obwohl sie den Ordner gar nicht anlegen,
  sondern nur **etwas darin** anlegen wollen. Für die Wurzel bedeutet das „die Wurzel selbst anlegen“, was verboten ist.
  Die Einstellungen (`JsonSettingsStore.ValidateLibraryFolder`) erlauben die Wurzel als Zielordner dagegen schon, deshalb fällt
  der Fehler erst beim Verschieben auf.

Betroffene Stellen (gleiches Muster):

| Stelle | Zweck | Folge heute bei Wurzel |
|---|---|---|
| `src/ComicBaeqqer.Tagging/Library/LibraryFilingService.cs` (~Z. 255, `policy.Resolve(targetFolder, FileAccessKind.Create)`) | Zielordner beim Ablegen einzelner Dateien | Fehler aus dem Bericht |
| `src/ComicBaeqqer.Tagging/Library/LibraryFilingService.Folders.cs` (~Z. 539, gleiche Prüfung) | Zielordner beim Ablegen ganzer Ordner | gleicher Fehler |
| `src/ComicBaeqqer.Web/Components/Dialogs/ConvertDialog.razor` (~Z. 105, `Policy.Resolve(picked.Folder, FileAccessKind.Create)`) | Zielordner beim Konvertieren | „In diesem Ordner dürfen keine Dateien angelegt werden“ |
| `src/ComicBaeqqer.Tagging/Settings/JsonSettingsStore.cs` (~Z. 669, `ValidateRenameDirectory`, `Check(directory, FileAccessKind.Create)`) | Zielordner der Umbenennung in den Einstellungen | Speichern wird abgelehnt |

## 12.1 Regel: Wurzel geschützt, Inhalt frei

* **Erlaubt** (sofern die Freigabe nicht schreibgeschützt ist): Dateien und Ordner **direkt in der Wurzel** anlegen, dorthin
  verschieben, kopieren, umbenennen, überschreiben und löschen. Die Wurzel ist damit ein ganz normaler Zielordner.
* **Weiterhin verboten:** die Wurzel selbst löschen, umbenennen, verschieben, ersetzen oder (beim Rückgängig machen) entfernen.
  Die Regel in `FileAccessPolicy.CheckCore` bleibt **unverändert**.
* Schreibgeschützte Freigaben bleiben schreibgeschützt (auch ihr Inhalt).

## 12.2 Neue Prüfart für „in diesen Ordner schreiben“

Damit das Muster nicht wieder falsch verwendet wird, bekommt die Richtlinie eine eigene, klar benannte Prüfung:

* `IFileAccessPolicy.CheckWritableDirectory(string path)` und `ResolveWritableDirectory(FileLocation location)` (Namen frei wählbar,
  im Code dokumentieren). Sie liefern `Allowed`, wenn
  * der Pfad in einer verfügbaren Freigabe liegt und die üblichen Prüfungen für Lesen/Auflisten besteht (Symlinks, `..`, Gerätepfade …),
  * die Freigabe **nicht schreibgeschützt** ist,
  * und es sich um die Wurzel **oder** einen Ordner darunter handelt (die Wurzel ist hier ausdrücklich erlaubt).
  Ob der Ordner schon existiert, prüft die Methode nicht; das bleibt Sache des Aufrufers wie bisher.
* Denial-Texte: „root is read-only“ bzw. die bisherigen Texte der Lese-Prüfung.
* Die vier Stellen aus der Tabelle verwenden die neue Prüfung statt `FileAccessKind.Create` auf den Ordner. Die Prüfungen für die
  **einzelnen Zieldateien** (`ResolveBelow(..., Create)`, `EnsureAllowed(target, Create)`) bleiben unverändert; sie liegen immer
  unterhalb des Zielordners und sind daher auch bei der Wurzel erlaubt.
* Danach alle übrigen Aufrufe von `Check/Resolve/EnsureAllowed(..., Create|Write|Delete)` im Repository durchgehen
  (`git grep -n "FileAccessKind\.\(Create\|Write\|Delete\)" -- src`) und bei jedem prüfen: Ist der übergebene Pfad das **Objekt, das
  verändert wird**, oder nur der **Ordner, in dem etwas passiert**? Für den zweiten Fall ebenfalls die neue Prüfung verwenden.
  Insbesondere ansehen: Explorer-Aktionen „Neuer Ordner“, Verschieben/Kopieren per Ordnerauswahl, Entpacken/Konvertieren, Upload,
  Bildbereinigung (`CleanupScope`), Duplikate (Papierkorb), Änderungsprotokoll/Rückgängig (Zurücklegen in die Wurzel muss gehen).
  Fundstellen und Entscheidung kurz im Commit oder in diesem Plan unter „Ergebnis“ festhalten.

## 12.3 Rückgängig und Papierkorb

* Rückgängig machen einer Ablage in die Wurzel verschiebt die Datei zurück; **leere Ordner, die die Ablage angelegt hat**, werden wie
  bisher entfernt, die **Wurzel selbst nie** (sie wurde ja nicht angelegt). Bitte im Code prüfen, dass das Aufräumen leerer Ordner an
  der Wurzel stoppt.
* Der Papierkorb der App (falls er in der Wurzel einer Freigabe liegt, z. B. `.trash`) bleibt unberührt.

## Technische Umsetzung

* `IFileAccessPolicy` / `FileAccessPolicy`: neue Methode(n) wie in 12.2, XML-Doku auf Englisch, mit Verweis auf diesen Plan.
  Die Doku an `IFileAccessPolicy` (Abschnitt über Write/Create/Delete) um den Satz ergänzen: „To check a directory that receives new
  entries, use CheckWritableDirectory; the root itself is a valid target directory.“
* `LibraryFilingService` (Dateien und ganze Ordner), `ConvertDialog`, `JsonSettingsStore.ValidateRenameDirectory` und alle in 12.2
  gefundenen Stellen umstellen. Fehlertexte für schreibgeschützte Freigaben bleiben wie sie sind.
* Fakes/Test-Doubles von `IFileAccessPolicy` in den Testprojekten um die neue Methode ergänzen.

**Tests:**
* `FileAccessPolicy`: Wurzel → `CheckWritableDirectory` erlaubt; Wurzel einer schreibgeschützten Freigabe → abgelehnt; Unterordner
  erlaubt; außerhalb der Freigaben, `..`, Symlink nach außen → abgelehnt. `Check(root, Create|Write|Delete)` bleibt **abgelehnt**
  (Regressionstest für den Schutz der Wurzel).
* `LibraryFilingService`: Zielordner = Wurzel einer Freigabe → Vorschau ohne Fehler, Ablage legt Datei (bzw. Serienordner) direkt in
  der Wurzel an; Kopieren in die Wurzel; ganzer Ordner in die Wurzel; Rückgängig verschiebt zurück und lässt die Wurzel stehen.
* Einstellungen: Umbenennungs-Zielordner = Wurzel lässt sich speichern.
* Konvertieren: Wurzel als Zielordner wählbar (bUnit oder Service-Test).

## Pakete

| Paket | Inhalt | benötigt |
|---|---|---|
| W1 | 12.1–12.3: neue Prüfung, alle Aufrufer umstellen, Durchsicht der übrigen Aufrufe, Tests | – |
| R11a | Review und Browsertest: Zielordner auf `Comics:/` stellen, Verschieben, Kopieren, ganzen Ordner ablegen, Rückgängig; Löschen/Umbenennen der Wurzel selbst ist im Explorer weiterhin nicht möglich | W1 |

Ein Agent für W1, danach ein Review-Agent. Unabhängig von Plan 13, kann parallel laufen.

## Annahmen, die du ändern kannst

1. Die Wurzel einer Freigabe ist ein vollwertiger Zielordner für alle Funktionen (Ablage, Kopie, Konvertieren, Umbenennen).
2. Die Wurzel selbst bleibt unantastbar (nicht löschen, umbenennen, verschieben, ersetzen).
3. Schreibgeschützte Freigaben bleiben komplett schreibgeschützt.
