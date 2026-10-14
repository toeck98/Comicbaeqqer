# Plan 3 – Projektansicht: ordnerübergreifend arbeiten

## Ziel

Ein **Projekt** ist eine benannte, dauerhaft gespeicherte Sammlung von Comic-Dateien aus
beliebigen Ordnern und Freigaben. Man füllt es über den Explorer und bearbeitet es danach wie
einen Ordner: dieselbe Dateiliste, derselbe Editor, dieselben Aktionen (Auto-Tag, Umbenennen,
Export, Sammelbearbeitung …). Beispiel: Ein Projekt „X-Men Crossover 1991“ enthält Hefte aus
`Comics/Marvel/X-Men`, `Comics/Marvel/X-Factor` und `Archiv/Scans`.

## Kernablauf: im Explorer sammeln, im Projekt alles auf einmal bearbeiten

Das ist der Hauptzweck der Projektansicht:

1. **Im Explorer auswählen:** einzelne Dateien (Klick, Strg+Klick), Bereiche (Shift+Klick),
   „Alle im Ordner“, gefilterte Treffer („Filter: `X-Men` → Alle auswählen“), ganze Ordner, auf
   Wunsch mit Unterordnern. Die Auswahl darf beliebig groß sein.
2. **Zum Projekt hinzufügen:** per Kontextmenü, Symbolleiste, Drag & Drop oder Tastenkürzel ins
   aktive Projekt. Danach wechselt man in den nächsten Ordner, auch in eine andere Freigabe, und
   sammelt weiter. Die Dateien bleiben physisch, wo sie sind; das Projekt merkt sich nur die Verweise.
3. **Im Projekt alle Dateien auf einmal bearbeiten:**
   - **Sammelbearbeitung der Metadaten:** „Alle auswählen“ (oder eine Teilmenge) → im Editor die
     gewünschten Felder setzen, z. B. Verlag, Serie, Genre, Altersfreigabe, Story-Arc, Tags,
     Mitwirkende hinzufügen oder entfernen. Felder mit unterschiedlichen Werten zeigen „‹verschiedene›“
     und bleiben unangetastet, solange man sie nicht ändert. Nur geänderte Felder werden geschrieben.
     Für Listenfelder (Genres, Tags, Charaktere …) wählt man „ersetzen“ oder „ergänzen“.
   - **Vorschau vor dem Speichern:** „N Dateien werden geändert: Feld X alt → neu“, mit einer
     Stichprobe pro Datei.
   - **Batch-Aktionen über das ganze Projekt:** Auto-Tag (Online-Erkennung), Umbenennen nach
     Vorlage (mit Vorschau), CBR → CBZ konvertieren, Tags löschen, Tags kopieren, Dateiname →
     Metadaten, CBL-Transformation.
   - Alles läuft als Hintergrund-Job mit Fortschritt und Abbruch. Fehler bei einer Datei halten den
     Rest nicht auf. Das Ergebnis pro Datei steht danach in der Projektliste (Erfolg / Fehler mit
     Grund) und lässt sich filtern; „nur fehlgeschlagene erneut ausführen“ ist ein Klick.
4. Das Projekt bleibt gespeichert. Man kann später weitermachen, Dateien ergänzen oder entfernen
   und erneut Aktionen über alle Dateien laufen lassen.

## Bedienung

* **Projekte im linken Bereich** unter den Freigaben: Liste der Projekte mit Anzahl der Dateien.
  Neues Projekt, Umbenennen, Beschreibung bearbeiten, Duplizieren, Löschen. Gelöscht wird nur das
  Projekt, nie die Dateien; vorher kommt eine Rückfrage.
* **Dateien hinzufügen** (aus dem Explorer):
  - Auswahl → „Zu Projekt hinzufügen …“ (Kontextmenü und Symbolleiste), mit Auswahl eines Projekts
    oder „Neues Projekt …“.
  - Drag & Drop von Dateien aus der Explorer-Liste auf ein Projekt in der linken Spalte.
  - Ordner hinzufügen: Ein Ordner (optional mit Unterordnern) fügt alle Comic-Dateien hinzu, die
    **zu diesem Zeitpunkt** darin liegen.
  - Duplikate werden ignoriert, mit dem Hinweis „3 Dateien waren bereits im Projekt“.
  - Ein aktives Projekt kann als **Ziel** gewählt werden. Dann fügt `Strg+P` bzw. eine Taste in der
    Explorer-Zeile die Auswahl direkt hinzu, ohne Dialog.
* **Projektansicht** (`/projekt/{id}`), gleiche Liste wie im Explorer, dazu:
  - Spalte **Ordner** (Freigabe › relativer Ordner) und eine Gruppierung nach Ordner, ein- und
    ausklappbar; alternativ flach, sortiert nach Serie/Nr.
  - **Eigene Reihenfolge** per Drag & Drop (z. B. Lesereihenfolge eines Crossovers) als zusätzliche
    Sortieroption.
  - Spalte **Projektstatus** pro Datei: Ergebnis der letzten Aktion (Erfolgreich, Keine Übereinstimmung,
    Niedrige Übereinstimmung, Fehler …, KI-REQ-04) mit Meldung. Danach lässt sich filtern, etwa „nur
    Dateien mit Problemen anzeigen“, und gezielt erneut ausführen.
  - „Aus Projekt entfernen“ entfernt nur den Verweis. „Im Explorer zeigen“ springt zum Ordner der Datei.
  - Alle Batch-Aktionen wirken auf die Auswahl oder auf das ganze Projekt.
* **Fehlende Dateien:** Wird eine Datei außerhalb von Comicbäcker verschoben oder gelöscht, steht
  sie mit dem Status „fehlt“ in der Liste (#187, #19). Es gibt „Erneut suchen“ (gleicher Name im
  selben Root, optional rekursiv) und „Entfernen“. Batch-Aktionen überspringen fehlende Dateien mit
  dem Status `Skipped`.
* **Umbenennen und Konvertieren in Comicbäcker** (z. B. CBR → CBZ, Umbenennen mit Verschieben in
  einen anderen Ordner) aktualisieren die Projekteinträge automatisch, sodass keine Verweise
  verloren gehen.
* **Import/Export:**
  - Projekt als CSV exportieren (Ordner, Datei, Serie, Nr., Status).
  - **Leseliste (.cbl) importieren** (letzte Ausbaustufe, siehe unten): Aus einer Leseliste wird ein
    Projekt in der Lesereihenfolge der Liste.

## Technische Umsetzung

### Speicherung

SQLite in `<DataDirectory>/comicbaecker.db`, dieselbe Datenbank wie der Metadaten-Index:

```sql
CREATE TABLE projects (
  id TEXT PRIMARY KEY,            -- GUID
  name TEXT NOT NULL,
  description TEXT,
  owner TEXT,                      -- Benutzername bei Windows-Auth, sonst NULL (= gemeinsam)
  shared INTEGER NOT NULL DEFAULT 0, -- mit Anmeldung: für alle sichtbar
  created_utc TEXT NOT NULL, modified_utc TEXT NOT NULL
);
CREATE TABLE project_items (
  item_id TEXT PRIMARY KEY,        -- GUID
  project_id TEXT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
  root_name TEXT,                  -- Name der Freigabe, NICHT der Serverpfad (NULL bei Platzhalter)
  relative_path TEXT,              -- relativ zum Root, mit '/' als Trenner (NULL bei Platzhalter)
  placeholder_json TEXT,           -- nur für Platzhalter aus dem CBL-Import (letzte Ausbaustufe)
  sort_order INTEGER NOT NULL,
  added_utc TEXT NOT NULL,
  last_status TEXT, last_message TEXT, last_run_utc TEXT
);
CREATE UNIQUE INDEX ux_project_file ON project_items(project_id, root_name, relative_path)
  WHERE root_name IS NOT NULL;
```

* Gespeichert wird **Freigabename + relativer Pfad**. Ändert der Admin den physischen Pfad einer
  Freigabe in `appsettings.json`, bleiben alle Projekte gültig. Wird eine Freigabe entfernt,
  erscheinen ihre Einträge als „Freigabe nicht verfügbar“ und werden nicht gelöscht.
* Unter Windows wird der Pfadvergleich für Duplikate ohne Groß-/Kleinschreibung durchgeführt,
  unter Linux mit.

### Dienste

* `IProjectStore` (Tagging oder Web, siehe unten): CRUD für Projekte und Einträge, Reihenfolge,
  Status schreiben. Thread-sicher, mit kurzlebigen Verbindungen und WAL-Modus.
* `ProjectFileSet : IFileSet` (Plan 2): Liefert die Einträge mit Existenzprüfung und Indexdaten.
  Explorer und Projekt teilen sich damit Dateiliste, Editor und Aktionen.
* **Pfadänderungen:** Der `TaggingService` und die Batch-Dienste (Umbenennen, Konvertieren)
  veröffentlichen ein Ereignis `FileMoved(alt, neu)` über einen `IFileEventBus`. `IProjectStore`
  und `IMetadataIndex` abonnieren es und aktualisieren ihre Einträge. Offene Ansichten anderer
  Benutzer werden ebenfalls benachrichtigt.
* **Job-Ergebnisse:** `IJobService` meldet pro Datei ein `FileResult`. Läuft ein Job aus einem
  Projekt heraus, wird der Status in `project_items.last_status` übernommen.
* **Mehrbenutzer** (entschieden): Ohne Anmeldung sind alle Projekte gemeinsam (`owner = NULL`).
  Mit Windows-Authentifizierung sieht jeder seine eigenen Projekte plus die als „geteilt“
  markierten. Dafür kommt die Spalte `shared INTEGER NOT NULL DEFAULT 0` in `projects` hinzu.
  Projekte ohne Besitzer, die vor dem Einschalten der Anmeldung angelegt wurden, bleiben für alle sichtbar.

### Auswirkungen auf das Grundgerüst

* Neu: `IProjectStore`, `Project`/`ProjectItem`-Modelle, `IFileSet` mit `FolderFileSet` und
  `ProjectFileSet`, `IFileEventBus` (`FileMoved`, `FileChanged`, `FileDeleted`).
* `comicbaecker.db` mit Migrationen in einem kleinen Schema-Versionierer, gemeinsam genutzt von
  `IMetadataIndex` und `IProjectStore`. Der Online-Cache bleibt in einer eigenen Datenbank, damit
  „Cache leeren“ keine Projekte löscht.
* UI: `ProjectsPanel` (linke Spalte), Seite `/projekt/{id}`, Dialog „Zu Projekt hinzufügen“.

## Tests

* Store: Anlegen, Duplikat-Erkennung (mit und ohne Groß-/Kleinschreibung), Reihenfolge,
  kaskadierendes Löschen, gleichzeitige Zugriffe.
* Ereignisse: Umbenennen und Konvertieren aktualisieren die Projekteinträge; eine nicht mehr
  vorhandene Freigabe wird als „nicht verfügbar“ markiert, nicht gelöscht.
* Batch über ein Projekt mit fehlenden Dateien: Diese erhalten `Skipped`, die übrigen werden verarbeitet.
* bUnit: Hinzufügen per Dialog und per Drag & Drop, Gruppierung nach Ordner, Statusfilter.

## Entscheidungen (14.10.2026)

1. Projekte: ohne Anmeldung gemeinsam für alle; mit Windows-Anmeldung eigene plus geteilte Projekte.
2. „Lebende“ Ordner, die neue Dateien automatisch aufnehmen, sind nicht im Standardumfang. Sie
   lassen sich später ergänzen.
3. Der CBL-Import (Leseliste → Projekt) kommt als **letztes Feature**, nachdem alle anderen
   Funktionen fertig und stabil sind. Er ist unabhängig von der CBL-*Transformation* aus dem
   Original (Metadaten-Umformung für ComicBookLover). Diese bleibt als Editor- und Batch-Aktion
   erhalten.

## Letzte Ausbaustufe: CBL-Import (Leseliste → Projekt)

**Was eine .cbl-Datei ist:** eine XML-Leseliste aus ComicRack, wie sie z. B. comicreadinglists.com
anbietet, Komga und Kavita importieren sie. Sie enthält keine Dateien, nur Verweise in
Lesereihenfolge:

```xml
<ReadingList>
  <Name>Secret Wars (2015)</Name>
  <Books>
    <Book Series="Secret Wars" Number="1" Volume="2015" Year="2015">
      <Database Name="cv" Series="82733" Issue="491733" />   <!-- optional: Comic-Vine-IDs -->
    </Book>
    …
  </Books>
</ReadingList>
```

**Ablauf:**

1. Unter „Projekte“ die Aktion „Leseliste importieren …“ wählen und die .cbl-Datei hochladen
   (Browser-Upload, Größe begrenzt) oder eine .cbl aus einer Freigabe auswählen.
2. Optional festlegen, in welchen Freigaben bzw. Ordnern gesucht wird. Standard sind alle Freigaben.
3. **Zuordnung** jedes Eintrags zu einer Datei über den Metadaten-Index, in dieser Reihenfolge:
   1. **Comic-Vine-Issue-ID** (`<Database Name="cv" Issue="…">`) gegen die in den Tags
      gespeicherte Issue-ID (Notes/Web). Das ist eindeutig.
   2. **Serie + Nummer + Band/Jahr**: Serie normalisiert (KI-REQ-09), Nummer über `IssueString`,
      Jahr mit ±1 Toleranz.
   3. **Serie + Nummer** ohne Jahr. Gibt es dann mehrere Kandidaten, wird nicht automatisch gewählt.
   Dateien ohne Tags werden nicht gefunden. Der Dialog zeigt deshalb an, wie viele Dateien in den
   gewählten Freigaben noch nicht indiziert bzw. getaggt sind, und bietet an, die Indizierung
   vorher anzustoßen.
4. **Vorschau-Dialog** vor dem Anlegen: Jede Zeile zeigt den Listeneintrag, die gefundene Datei und
   die Trefferart (ID / Serie+Nr+Jahr / unsicher / mehrere / nicht gefunden). Mehrdeutige Einträge
   wählt man per Auswahlliste; nicht gefundene können manuell über den Explorer zugeordnet oder
   übersprungen werden.
5. Danach entsteht ein **Projekt** mit dem Namen der Leseliste. Die eigene Reihenfolge entspricht
   der Liste. Nicht gefundene Einträge bleiben als **Platzhalter** („fehlt im Bestand“) in der
   Reihenfolge stehen. So sieht man, welche Hefte noch fehlen, und kann sie später zuordnen.
6. Optional: Export der Fehlliste als CSV oder Text.

**Technik:**

* `CblReadingListParser` (Core) liest tolerant: BOM, Encoding, fehlende Attribute, unbekannte
  Elemente, `Database`-Einträge anderer Quellen (werden ignoriert, aber aufbewahrt). Die
  XML-Verarbeitung ist gegen XXE abgesichert (`DtdProcessing.Prohibit`).
* `ReadingListMatcher` (Tagging) arbeitet auf `IMetadataIndex`. Dafür speichert der Index zusätzlich
  die Comic-Vine-Issue-ID und die Series-ID je Datei.
* Platzhalter: `project_items` erhält `placeholder_json TEXT NULL` (Serie/Nr./Band/Jahr/IDs). Bei
  Platzhaltern sind `root_name` und `relative_path` leer. Der Primärschlüssel wird dafür auf eine
  eigene `item_id` umgestellt. Das ist schon im Grundgerüst so vorzusehen, damit später keine
  Migration nötig ist.
* Tests: Parser mit echten Listen (verschiedene Generatoren), Matcher mit allen Trefferarten,
  Ähnlichkeit von Seriennamen (Umlaute, „The“, Satzzeichen), Platzhalter nachträglich zuordnen.

**Reihenfolge im Gesamtplan:** erst nach Explorer, Projekten, Editor, Online-Suche/Auto-Tag,
Umbenennen, Export und 7-Zip-Integration, also als letztes Feature vor dem Abschluss.
