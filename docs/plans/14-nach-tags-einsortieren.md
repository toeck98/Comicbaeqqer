# Plan 14 – Getaggte Dateien in Ordner nach ihren Tags einsortieren

## Ausgangslage (Stand 18.10.2026)

* **Umbenennen** (Plan 7 §7.6, Einstellungen → Umbenennen) kann mit „Dateien beim Umbenennen verschieben“ bzw. „Nur verschieben“
  (`FileRenameSettings.Move`/`OnlyMove`, `FileRenamerOptions.MoveOnly`) Dateien in Ordner aus der Vorlage legen. Das ist aber an
  die Umbenennungsvorlage und den festen Ordner `FileRename.Dir` gekoppelt und für „ordne mir das mal ein“ umständlich.
* **In Bibliothek verschieben** (Plan 9, 11) legt fertige Dateien in den Zielordner der Bibliothek (Comic/Manga), mit Serienordner.
  Nach dem Auto-Tag geht das automatisch (`LibrarySettings.MoveAfterAutoTag`, Schalter im Auto-Tag-Dialog,
  `WorkspaceActions.WithLibraryStep`). Dateien, die nicht abgelegt werden (nicht bereit, Konflikt, Allgemein mit „Nicht verschieben“),
  bleiben liegen, wo sie sind.
* Reihenfolge der Schritte im Auto-Tag-Auftrag heute (`WorkspaceActions.Online.cs`):
  Taggen → Cover → Umbenennen nach dem Taggen → In Bibliothek verschieben.
* **Es fehlt:** Getaggte Dateien **dort, wo sie liegen** (typisch: im Download-Ordner), in Ordner nach ihren Tags einzusortieren, z. B.
  `Downloads/batman_01.cbz` → `Downloads/Batman (2016)/batman_01.cbz`. Per Knopfdruck mit Übersicht vorher und automatisch nach dem
  Auto-Tag.

## 14.1 Was „Einsortieren“ macht

* Für jede Datei wird aus ihren Tags ein **Ordnerpfad** gebildet (Vorlage, gleiche Sprache wie die Umbenennungsvorlage, mehrere Ebenen
  mit `/` erlaubt, z. B. `{publisher}/{series} ({volume})`). Die Datei wird **in diesen Ordner unterhalb eines Basisordners** verschoben.
* **Der Dateiname bleibt gleich.** In der Übersicht (Knopfdruck) gibt es zusätzlich das Kästchen „Dabei auch umbenennen (Vorlage aus
  *Einstellungen → Umbenennen*)“, Standard aus.
* **Basisordner** (wohin einsortiert wird), in dieser Reihenfolge:
  1. Liegt die Datei in einem **Download-Ordner** (Plan 9/11), ist es der Download-Ordner selbst (bei verschachtelten der tiefste).
  2. Liegt sie in einem **Zielordner der Bibliothek**, ist es dieser Zielordner (damit lässt sich die Bibliothek nachträglich aufräumen).
  3. Sonst der **Ordner, in dem die Datei liegt**.
  In der Übersicht kann man stattdessen „Ordner der jeweiligen Datei“ oder „anderen Ordner wählen …“ (Ordnerauswahl, nur beschreibbare
  Freigaben) einstellen. Die Wurzel einer Freigabe ist ein gültiger Basisordner (siehe Plan 12).
* **Schon einsortiert:** Liegt die Datei bereits im errechneten Ordner (Vergleich der Ordnernamen mit der vorhandenen Normalisierung,
  `UnicodeText.NormFold`, ohne Groß/Klein), passiert nichts. Es entsteht also nie `Batman/Batman/…`, auch nicht beim zweiten Lauf oder
  wenn „Umbenennen nach dem Taggen“ die Datei schon in einen Unterordner gelegt hat.
* **Ähnliche Ordner:** Gibt es im Basisordner schon einen Ordner, der nach Normalisierung gleich heißt (z. B. `Batman (2016)` und
  `batman (2016)`), wird **dieser** verwendet. Ähnliche, aber nicht gleiche Ordner (ohne Jahr, ohne Artikel; Logik aus Plan 11 K3,
  `MergeIntoExistingFolders`) werden in der Übersicht als Vorschlag angezeigt, nie ungefragt verwendet. Im Automatikmodus nur bei
  Gleichheit.
* **Fehlende Angaben:** Ergibt die Vorlage einen leeren Ordnernamen oder fehlt ein Pflichtteil (Standard: Serie), wird die Datei **nicht**
  verschoben und als „fehlende Angaben: Serie“ gemeldet. Es gibt keinen Ordner „Unbekannt“.
* **Konflikt:** Gibt es im Ziel schon eine Datei gleichen Namens, wird sie **nie überschrieben**. In der Übersicht wählbar je Zeile:
  „überspringen“ (Standard) oder „mit Nummer anhängen“ (`GetUniquePath`). Im Automatikmodus wird übersprungen.
* **Leere Ordner** am alten Ort werden danach entfernt (Schalter, Standard an), aber nie der Basisordner, ein Download- oder Zielordner
  oder die Wurzel einer Freigabe.
* **Begleitdateien** (cover.jpg, series.json …) bleiben liegen. Ganze Ordner werden nicht umgezogen; dafür gibt es „Serie fertig:
  Ordner“ aus Plan 11.
* **Rückgängig:** Ein Lauf ist ein Auftrag im Änderungsprotokoll (eigene Aktion „In Ordner einsortiert“). Rückgängig legt die Dateien
  zurück und entfernt die dabei angelegten, dann leeren Ordner.

## 14.2 Per Knopfdruck mit Übersicht

**Aufruf:**
* Auswahl-Werkzeugleiste und Kontextmenü der Dateiliste: **„In Ordner einsortieren …“** (für die ausgewählten Dateien; ausgewählte
  Ordner bedeuten alle Comics darin, rekursiv, wie bei den anderen Massenaktionen).
* Kontextmenü eines Ordners im Baum/in der Liste: „Inhalt in Ordner einsortieren …“.
* Projektansicht: gleiche Aktion für die Auswahl.

**Übersicht (Dialog, aufgebaut wie die Umbenennen-Vorschau `RenamePreviewDialog`):**
* Oben: Vorlage (vorbelegt aus den Einstellungen, hier änderbar mit Live-Vorschau, Knopf „als Standard speichern“), Basisordner-Auswahl
  (14.1), Kästchen „Dabei auch umbenennen“, Kästchen „Leere Ordner entfernen“.
* Tabelle je Datei: Auswahlkästchen, bisheriger Ort (Anzeigepfad), **neuer Ort**, Status:
  *wird verschoben* · *schon einsortiert* · *fehlende Angaben: …* · *Ziel existiert* (mit Auswahl überspringen/Nummer) ·
  *ähnlicher Ordner vorhanden: „…“ verwenden?* (Kästchen).
  Neue Ordner sind markiert („neu“). Nach Zielordner gruppierbar, damit man sieht, was zusammenkommt.
* Unten: Zusammenfassung „12 Dateien werden in 3 Ordner verschoben (2 neu), 4 schon einsortiert, 1 fehlende Angaben“; Knopf
  **„Einsortieren“** (nur aktiv, wenn mindestens eine Zeile ausgewählt ist) und „Abbrechen“.
* Die Ausführung läuft als Auftrag mit Fortschritt (wie Umbenennen); danach Meldung mit Anzahl und Link „Rückgängig“.
* Ungespeicherte Änderungen im Editor: vorher die übliche Frage „Speichern / Verwerfen / Abbrechen“.

## 14.3 Automatisch nach dem Auto-Tag und das Zusammenspiel mit „In Bibliothek verschieben“

**Neuer Schalter im Auto-Tag-Dialog:** „Nach Auto-Tag in Ordner einsortieren“. Vorgabe aus den Einstellungen
(`SortAfterAutoTag`, Standard aus), die Auswahl wird wie bei „In Bibliothek verschieben“ als Vorgabe für den nächsten Lauf gespeichert.

**Zusammenspiel – Regel: Bibliothek hat Vorrang, Einsortieren fängt den Rest auf.**

| „In Bibliothek verschieben“ | „In Ordner einsortieren“ | Ergebnis |
|---|---|---|
| aus | aus | wie heute, Dateien bleiben liegen |
| aus | an | alle erfolgreich getaggten Dateien werden einsortiert |
| an | aus | wie heute (Plan 11) |
| an | an | Dateien, die in die Bibliothek gehen, werden **nur** dorthin verschoben (dort legt die Ablage ihren Serienordner selbst an). Alle **übrigen** erfolgreich getaggten Dateien werden im Download-Ordner einsortiert: nicht bereit für die Bibliothek, Konflikt im Ziel, Allgemein mit „Nicht verschieben“, kein Zielordner für die Kategorie. |

* Begründung: Eine Datei zuerst einzusortieren und gleich danach in die Bibliothek zu verschieben, wäre ein unnötiger zweiter Umzug
  und ergäbe zwei Einträge im Protokoll. Umgekehrt landen nicht ablegbare Dateien so trotzdem geordnet im Download-Ordner, wo man sie
  nacharbeiten und später mit „In Bibliothek verschieben“ abholen kann (die Ablage findet sie dort wie jede andere Datei).
* **Reihenfolge der Schritte im Auftrag:** Taggen → Cover → Umbenennen nach dem Taggen → In Bibliothek verschieben → **Einsortieren**.
  Der Einsortier-Schritt bekommt die Dateien mit ihren aktuellen Pfaden aus dem Ergebnis des Bibliotheks-Schritts (`NewPath`) und
  überspringt alle, die in die Bibliothek verschoben wurden.
* **Gleiche Auftrags-Id** für alle Schritte: Ein „Rückgängig“ für den Auto-Tag-Lauf macht Tags, Umbenennen, Ablage und Einsortieren
  gemeinsam rückgängig (in umgekehrter Reihenfolge).
* **Keine Rückfragen mitten im Lauf:** Konflikte werden übersprungen, ähnliche (nicht gleiche) Ordner nicht verwendet, fehlende Angaben
  nicht verschoben. Basisordner ist immer die Regel aus 14.1 (Download-Ordner → Zielordner → eigener Ordner).
* **Zusammenfassung** am Ende ergänzt wie beim Bibliotheks-Schritt: „In Ordner einsortiert: 8, schon einsortiert: 2, nicht einsortiert:
  1 (batman_07.cbz: Ziel existiert)“. Höchstens 5 Gründe, danach „…“.
* **Hinweis im Dialog**, wenn beide Schalter an sind: „Dateien, die in die Bibliothek verschoben werden, werden nicht einsortiert. Die
  übrigen werden im Download-Ordner nach Tags einsortiert.“
* **Hinweis bei doppelter Ordnerbildung:** Ist „Umbenennen nach dem Taggen“ an und enthält dessen Vorlage Ordnerteile (`/`) mit
  Verschieben, zeigen Auto-Tag-Dialog und *Einstellungen → Einsortieren* eine Warnung, dass die Datei dann schon durch das Umbenennen
  verschoben wird. Durch die Regel „schon einsortiert“ entsteht trotzdem keine doppelte Verschachtelung.
* Ein Fehler im Einsortier-Schritt bricht den Auftrag nicht ab: Tags (und Ablage) bleiben gespeichert, Meldung als Warnung (wie
  `WithLibraryStep`).

## 14.4 Einstellungen

Neuer Abschnitt **„Einsortieren“** (eigener Tab oder Abschnitt im Tab „Ablage“, die Umsetzung entscheidet nach Platz):
* **Ordnervorlage** (Standard leer = Serienordner-Vorlage der Bibliothek, `LibrarySettings.SeriesFolderTemplate`, also `{series}`).
  Mit Live-Vorschau an einer Beispieldatei, Prüfung der Vorlage beim Speichern (ungültige Vorlage wird abgelehnt).
* **Pflichtfelder** für das Einsortieren (Standard: Serie), Auswahl wie bei den Pflichtfeldern der Ablage.
* **Leere Ordner nach dem Einsortieren entfernen** (Standard an).
* **Nach Auto-Tag einsortieren** (Vorgabe für den Auto-Tag-Dialog, Standard aus).
* Laden tolerant (KI-REQ-13): ältere `settings.json` ohne den Abschnitt bekommen die Standardwerte.

## Technische Umsetzung

* **Modell:** `SortSettings` (oder `FolderSortSettings`) in `AppSettings`: `FolderTemplate`, `RequiredFields`, `RemoveEmptyFolders`,
  `SortAfterAutoTag`. Validierung in `JsonSettingsStore` (Vorlage parsebar).
* **Service** `IFolderSortService` im Projekt `ComicBaeqqer.Tagging` (Ordner `Library` oder eigener Ordner `Sorting`):
  * `PreviewAsync(FolderSortRequest)` → Zeilen mit Quelle, Ziel, Status, Konflikt, Vorschlag ähnlicher Ordner, neue Ordner.
  * `ExecuteAsync(plan, jobId, progress, ct)` → verschiebt mit den vorhandenen sicheren Dateioperationen, schreibt das
    Änderungsprotokoll, entfernt leere Ordner.
  * `SortAfterTaggingAsync(BatchResult afterLibrary, TaggingContext, Guid jobId, ct)` für den Automatikmodus (analog
    `ILibraryFilingService.FileAfterTaggingAsync`), überspringt in die Bibliothek verschobene Dateien.
  * Ordnername über `IFileRenamer.DetermineName` mit `MoveOnly = true` und der Ordnervorlage (liefert Ordnerteile + Originalname,
    bereinigt wie beim Umbenennen). „Dabei auch umbenennen“ = `Move = true` mit Vorlage `ordnervorlage + "/" + umbenennungsvorlage`.
  * Basisordner über `LibraryFolderMap` (Download-/Zielordner) und `IFileAccessPolicy`; für den Basisordner die Prüfung „in diesen
    Ordner schreiben“ aus Plan 12 verwenden, nicht `FileAccessKind.Create` auf den Ordner.
  * Wiederverwenden statt kopieren: Normalisierung und Suche ähnlicher Ordner, Entfernen leerer Ordner, Konfliktbehandlung und
    Protokollierung aus `LibraryFilingService` in gemeinsame Hilfen auslagern, wenn sie dort privat sind.
* **Änderungsprotokoll:** neue `ChangeAction.SortIntoFolder` mit deutschem Text „In Ordner einsortiert“ im Protokoll und in den
  Rückgängig-Texten; Rückgängig wie bei `MoveToLibrary` (zurücklegen, angelegte leere Ordner entfernen).
* **Web:** `FolderSortDialog` (Übersicht), Aktion in `IWorkspaceActions` (`SortIntoFoldersAsync`), Einträge in Werkzeugleiste,
  Kontextmenüs und Projektansicht; `WithSortStep` in `WorkspaceActions` und Einbau in die Auto-Tag-Kette **nach** `WithLibraryStep`;
  Schalter und Hinweise im `AutoTagStartDialog`, `AutoTagStartResult` um `SortIntoFolders` erweitern; Persistieren wie
  `MoveAfterAutoTag`.
* Englische Code-Doku, deutsche Oberflächentexte.

**Tests:**
* Service: Ordnerbildung aus Vorlage (eine/mehrere Ebenen, ungültige Zeichen), Basisordner-Regeln (Download, verschachtelte
  Download-Ordner, Zielordner, sonst eigener Ordner, Wurzel einer Freigabe), „schon einsortiert“ (auch nach Umbenennen mit Ordnerteil,
  zweiter Lauf ändert nichts), gleicher Ordner mit anderer Schreibweise wird verwendet, ähnlicher nur vorgeschlagen, fehlende Angaben,
  Konflikt überspringen/nummerieren, nie überschreiben, leere Ordner entfernen (nie Basis-/Rollenordner/Wurzel), schreibgeschützte
  Freigabe, Rückgängig.
* Auto-Tag-Kette: alle vier Kombinationen der Tabelle in 14.3, übrig gebliebene Dateien werden einsortiert, gemeinsame Auftrags-Id,
  ein Rückgängig für alles, Fehler im Schritt bricht nicht ab, Zusammenfassungstext.
* bUnit: Übersicht (Status je Zeile, Zusammenfassung, Knopf deaktiviert ohne Auswahl, Vorlage ändern aktualisiert die Vorschau),
  Schalter und Hinweise im Auto-Tag-Dialog, Einstellungen.

## Pakete

| Paket | Inhalt | benötigt |
|---|---|---|
| S1 | Einstellungen (14.4), `IFolderSortService` mit Vorschau, Ausführung, Protokoll und Rückgängig, gemeinsame Hilfen aus der Ablage auslagern, Service-Tests | Plan 12 (W1) |
| S2 | Übersicht-Dialog und Aufrufe per Knopfdruck (14.2), Einstellungs-Oberfläche, bUnit-Tests | S1 |
| S3 | Automatikmodus (14.3): Schritt in der Auto-Tag-Kette nach der Bibliothek, Schalter, Hinweise, Zusammenfassung, Tests | S1 |
| R12 | Review und Browsertest: Knopfdruck mit Übersicht, Auto-Tag mit allen vier Schalter-Kombinationen, Rückgängig, Download-Ordner Allgemein/Comic/Manga, NAS-Pfade | S2, S3 |

S2 und S3 berühren beide `WorkspaceActions` und den Auto-Tag-Dialog bzw. die Dialogverträge; daher nacheinander ausführen (S2, dann
S3), nicht parallel. S1 setzt Plan 12 voraus, weil der Basisordner die Wurzel einer Freigabe sein darf.

## Annahmen, die du ändern kannst

1. Beim Einsortieren bleibt der **Dateiname** gleich; Umbenennen nur auf Wunsch in der Übersicht.
2. Basisordner ist der **Download-Ordner**, in dem die Datei liegt (sonst Zielordner, sonst ihr eigener Ordner).
3. Standardvorlage = **Serienordner-Vorlage der Bibliothek** (`{series}`), damit Download-Ordner und Bibliothek gleich aufgebaut sind.
4. Sind beide Schalter an, hat **die Bibliothek Vorrang**, Einsortieren fängt nur den Rest auf.
5. Im Automatikmodus wird **nie** überschrieben, nie ein nur ähnlicher Ordner verwendet und nie nachgefragt.
6. Begleitdateien und ganze Ordner werden nicht mit einsortiert.
7. Ohne Serie (Pflichtfeld) wird nicht einsortiert; es gibt keinen Sammelordner „Unbekannt“.
