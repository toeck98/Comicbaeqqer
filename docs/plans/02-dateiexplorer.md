# Plan 2 – Dateiexplorer: freigegebene Laufwerke direkt durchsuchen und bearbeiten

## Ziel

Im Original muss man Dateien zuerst über „Open“ in eine Liste laden, bevor man sie bearbeiten
kann. ComicBäqqer startet stattdessen mit einem **Explorer** über alle in der Konfiguration
freigegebenen Roots. Ein Klick auf eine Datei öffnet sie sofort im Editor. Eine Mehrfachauswahl
genügt, um Batch-Aktionen auszuführen. Ein separater Ladeschritt entfällt.

## Bedienung

```
┌───────────────┬───────────────────────────────────────────────┬──────────────────────┐
│ Freigaben     │ ◀ ▶ ⟳  Comics › Marvel › X-Men      [Filter…] │ Cover / Seiten       │
│ ▸ Comics      │ ☐ Name           Format Größe Tags Serie  Nr. │                      │
│   ▸ Marvel    │ ☐ X-Men 001.cbz  CBZ    45MB  ✔   X-Men  1    │ [Cover]              │
│     ▸ X-Men   │ ☐ X-Men 002.cbr  CBR    44MB  –               │                      │
│ ▸ Archiv (RO) │ …                                             ├──────────────────────┤
│               │ [Unterordner einbeziehen] [Liste|Kacheln]     │ Metadaten-Editor     │
│ Projekte ▾    │ Auswahl: 2 Dateien → [Auto-Tag][Umbenennen]…  │ (Tabs)               │
└───────────────┴───────────────────────────────────────────────┴──────────────────────┘
```

* **Linke Spalte, Baum:** Die konfigurierten Roots heißen hier „Freigaben“ und sind mit ihrem
  Namen beschriftet, nie mit dem Serverpfad. Nur-Lesen-Roots tragen ein Schloss-Symbol. Ordner
  werden erst beim Aufklappen geladen. Darunter liegt der Bereich „Projekte“ (siehe Plan 3).
* **Mitte, Dateiliste des aktuellen Ordners:**
  - Breadcrumb, Zurück/Vor, Aktualisieren. Die Adresse steht in der URL
    (`/explorer/Comics/Marvel/X-Men`, also relativ zum Root-Namen). So funktionieren Lesezeichen
    und Links an Kollegen, ohne dass der Serverpfad sichtbar wird.
  - Zuerst die Unterordner, dann die Comic-Dateien (cbz/zip, cbr/rar, cb7/7z, cbt/tar und
    optional Ordner mit Bildern als „Ordner-Comic“). Andere Dateien sind ausgeblendet; ein Schalter
    blendet sie ein.
  - Spalten: Name, Format (nach **Inhalt** erkannt, mit Warnsymbol bei falscher Endung, vgl. #820),
    Größe, Geändert, Tags vorhanden, Serie, Nr., Jahr, Verlag, Seitenzahl, Schreibschutz,
    Status der letzten Aktion. Die Spalten sind sortierbar und ein-/ausblendbar; die
    Nr.-Sortierung ist natürlich (#475). Ein Filterfeld durchsucht Name und Serie.
  - **Ansichten:** Liste (virtualisiert, ruckelfrei auch bei mehreren tausend Dateien) oder
    Kacheln mit Cover-Thumbnails.
  - **„Unterordner einbeziehen“** zeigt alle Comics unterhalb des aktuellen Ordners flach an. Das
    ist praktisch für Batch-Aktionen auf einen ganzen Verlag. Die Tiefe und die Zahl der Treffer
    sind begrenzt; die Suche bricht ab, wenn man den Ordner wechselt.
  - Auswahl: Klick, Strg/Shift-Klick, „Alle auswählen“, Tastatur (Pfeile, Leertaste, Entf = Tags löschen nach Rückfrage).
* **Rechts, Editor und Cover:**
  - **Eine Datei ausgewählt:** Cover und Metadaten-Editor werden sofort geladen. Ungespeicherte
    Änderungen sind markiert. Wechselt man die Datei mit ungespeicherten Änderungen, fragt
    ComicBäqqer „Speichern / Verwerfen / Abbrechen“. Zusätzlich gibt es „Speichern & nächste“.
  - **Mehrere Dateien ausgewählt:** Sammelbearbeitung. Nur geänderte Felder werden auf alle
    Dateien angewendet (KI-REQ-01, Feature #23/#757). Unterschiedliche Werte werden als
    „‹verschiedene›“ angezeigt.
* **Aktionen** (Symbolleiste und Kontextmenü, wirken auf die Auswahl): Online suchen (eine Datei),
  Auto-Tag, Umbenennen (mit Vorschau), Als CBZ exportieren/konvertieren, Tags löschen, Tags
  kopieren, Dateiname → Metadaten, CBL-Transformation, **Zu Projekt hinzufügen …**, Pfad kopieren.
  Länger laufende Aktionen werden zu Hintergrund-Jobs mit Fortschritt und lassen sich abbrechen.
  Der Explorer bleibt währenddessen bedienbar.
* In Nur-Lesen-Roots sind Schreibaktionen deaktiviert und zeigen einen Hinweis. Lesen, Online-Suche
  und Export **in einen beschreibbaren Root** sind weiterhin möglich.

## Technische Umsetzung

### Dateisystem-Zugriff

* `IFileBrowserService` (Web) baut auf `IFileAccessPolicy` (Core) auf. Jede Anfrage enthält
  `RootName + relativer Pfad`. Der Server löst das zu einem absoluten Pfad auf, normalisiert ihn,
  folgt Symlinks/Junctions und prüft erneut gegen die Roots. `..`, absolute Pfade und
  Alternate Data Streams (`:`) werden abgelehnt.
* Ordnerinhalte werden asynchron mit `Directory.EnumerateFileSystemEntries` gestreamt.
  Zugriffsfehler eines einzelnen Unterordners (z. B. fehlende NTFS-Rechte) erscheinen als
  gesperrter Ordner und brechen die Auflistung nicht ab.
* **Aktualisierung:** Für lokale Laufwerke gibt es einen `FileSystemWatcher` pro geöffnetem Ordner
  mit Entprellung. Auf Netzlaufwerken ist der Watcher unzuverlässig; deshalb wird zusätzlich beim
  Öffnen eines Ordners neu gelesen, und es gibt die Taste „Aktualisieren“. Eigene Aktionen
  (Umbenennen, Konvertieren, Speichern) aktualisieren die Ansicht sofort.

### Metadaten-Index (damit die Spalten schnell erscheinen)

* `IMetadataIndex` liegt als SQLite-Tabelle in `<DataDirectory>/comicbaeqqer.db` mit
  `(Pfad, Größe, mtime) → Format, hat Tags, Serie, Nr., Jahr, Verlag, Seitenzahl, Cover-Hash, Lesefehler`.
* Beim Öffnen eines Ordners zeigt der Explorer sofort Name, Größe und Datum. Ein Hintergrunddienst
  liest dann die ComicInfo.xml der Dateien ohne gültigen Indexeintrag und füllt die Spalten nach
  und nach. Der sichtbare Bereich hat Vorrang, parallel laufen höchstens N Dateien. Die Arbeit
  bricht ab, wenn der Ordner verlassen wird.
* Ein Eintrag ist gültig, solange Größe und mtime stimmen. Eigene Schreibaktionen aktualisieren
  den Index sofort.
* **Thumbnails:** Ein Endpunkt `/api/thumb?root=…&path=…` erzeugt sie bei Bedarf mit SkiaSharp
  und speichert sie in `<DataDirectory>/cache/thumbs`, mit Größenlimit und LRU. Jede Anfrage wird
  gegen die Policy geprüft.

### Gleichzeitiges Arbeiten mehrerer Benutzer

* Beim Laden merkt sich der Editor Größe und mtime der Datei. Hat sich die Datei beim Speichern
  inzwischen geändert (anderer Benutzer, anderes Programm), warnt ComicBäqqer: „Datei wurde
  zwischenzeitlich geändert – neu laden / trotzdem speichern“.
* Pro Datei sorgt eine serverweite Sperre (`IPathLockProvider`) dafür, dass nie zwei Vorgänge
  gleichzeitig in dieselbe Datei schreiben (KI-REQ-12).

### Auswirkungen auf das Grundgerüst

* Das Konzept „Dateiliste laden“ (`IWorkspace` mit Dateien hinzufügen/entfernen) wird ersetzt durch
  **`IFileSet`**: eine Quelle von Dateien mit zwei Implementierungen, `FolderFileSet` (Explorer,
  optional rekursiv) und `ProjectFileSet` (Plan 3). Dateiliste, Editor und Aktionen arbeiten nur
  gegen `IFileSet` und die Auswahl. Damit funktionieren Explorer und Projekt identisch.
* `IWorkspace` behält nur noch den Zustand pro Sitzung: aktives `IFileSet`, Auswahl, geladene
  Metadaten, Dirty-Flag und Lese-/Schreibformat.
* Neu: `IMetadataIndex`, `IThumbnailService`, `FileEntry`-DTO (RootName, RelativePath, Name,
  Format, Größe, mtime, Indexdaten, Capabilities).
* Seiten: `/explorer/{root}/{**path}` ist die Startseite. Der „Ordner öffnen“-Dialog des Originals
  und `FolderPicker` als Dateilade-Dialog entfallen. Ein Ordner-Auswahldialog bleibt nur für
  Zielordner (Export, Verschieben beim Umbenennen).

## Tests

* Policy-Tests: `..`, absolute Pfade, Symlink/Junction nach außen, Groß-/Kleinschreibung unter
  Windows, UNC-Pfade, ADS, Nur-Lesen-Root.
* Index-Tests: Invalidierung über mtime/Größe, Lesefehler werden gespeichert und nicht endlos
  wiederholt, eine erneute Prüfung ist möglich.
* bUnit-Tests: Navigation, Breadcrumb, Mehrfachauswahl, Dirty-Rückfrage beim Wechsel, deaktivierte
  Schreibaktionen im Nur-Lesen-Root.
* Leistungstest: Ein Ordner mit 5.000 Dateien zeigt die Grundliste in unter 1 s; die Indexspalten
  füllen sich im Hintergrund.

## Offene Punkte für dich

1. Wie viele Dateien liegen ungefähr in den größten Ordnern? Davon hängt ab, ob die Liste
   virtualisiert wird (ist geplant) oder zusätzlich paginiert werden muss.
2. Liegen die Comics auf **Netzlaufwerken** (UNC/NAS)? Dann muss das Dienstkonto des Servers dort
   Leserechte, bzw. für beschreibbare Roots Schreibrechte, haben. Das richtet der Admin ein, nicht
   ComicBäqqer.
