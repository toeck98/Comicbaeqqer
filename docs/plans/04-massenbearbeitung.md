# Plan 4 – Massenbearbeitung mit Variablen

## Ziel

Für eine beliebige Gruppe von Dateien soll man **alle oder nur einzelne Tags auf einmal setzen**
können. Diese Gruppe kann eine Auswahl im Explorer, eine Auswahl im Projekt oder ein ganzes
Projekt sein. Ein solches Feature hatte ComicTagger nicht. Jede Datei bekommt den gleichen Wert,
es sei denn, der Wert enthält **Variablen**. Dann wird er pro Datei ausgewertet, z. B. laufende
Nummer, Dateiname oder vorhandene Feldwerte. So kann man eine Gruppe markieren und im
Feld „Nummer“ (Issue) mit `{n}` alle Dateien durchnummerieren.

## Bedienung

### 1. Gruppe auswählen

Im Explorer oder im Projekt mehrere Dateien markieren (Strg/Shift-Klick, „Alle auswählen“,
Filter). Der Editor rechts wechselt automatisch in den **Massenbearbeitungs-Modus**. Das erkennt
man an der Kopfzeile „Massenbearbeitung – 24 Dateien“.

### 2. Felder bearbeiten

Der Editor zeigt dieselben Felder wie bei einer einzelnen Datei:

* Ist der Wert in allen ausgewählten Dateien gleich, steht er im Feld.
* Sind die Werte unterschiedlich, zeigt das Feld grau „‹verschiedene›“. Ein Tooltip nennt die
  häufigsten Werte mit Anzahl.
* Ein Feld wird erst geändert, wenn man es anfasst. Dann ist es farbig markiert und hat ein
  ✕ zum Zurücksetzen. Nicht angefasste Felder bleiben in jeder Datei, wie sie sind.

Jedes Feld hat einen **Modus**, wählbar über ein kleines Menü am Feld:

| Feldart | Modi |
|---|---|
| Text- und Zahlfelder (Serie, Nummer, Titel, Band, Jahr, Monat, Tag, Anzahl, Verlag, Imprint, Format, Sprache, Zusammenfassung, Notizen, …) | **Setzen** (Wert, Variablen erlaubt) · **Leeren** · **Suchen & Ersetzen** (Text oder regulärer Ausdruck mit `$1`-Gruppen) |
| Listenfelder (Genres, Tags, Charaktere, Teams, Orte, Story-Arcs, Weblinks, …) | **Ersetzen durch** · **Hinzufügen** · **Entfernen** · **Leeren** (Einträge dürfen Variablen enthalten) |
| Auswahlfelder (Manga, Altersfreigabe, Schwarz-Weiß, …) | Wert wählen · **Leeren** |
| Mitwirkende | **Hinzufügen** (Person + Rolle + Haupt-Flag) · **Entfernen** (nach Person und/oder Rolle) · **Alle ersetzen** · **Leeren** |

Bewusst nicht per Massenbearbeitung änderbar ist die Seitenliste (Seitentypen, Reihenfolge), denn
sie gehört immer zu genau einer Datei.

### 3. Variablen einfügen

Neben jedem Text- und Zahlfeld sitzt eine Schaltfläche **{x}**. Sie öffnet ein Menü mit allen
Variablen und fügt die gewählte an der Cursorposition ein. Man kann die Variablen auch direkt tippen.

**Syntax:** Es gilt dieselbe Syntax wie bei den Umbenennen-Vorlagen (Spec 07, §1). Man muss sich
also nur eine Schreibweise merken.

| Variable | Bedeutung | Beispiel |
|---|---|---|
| `{n}` | laufende Nummer in der gewählten Reihenfolge (Start und Schritt einstellbar, siehe unten) | `1`, `2`, `3` |
| `{n:03}` | laufende Nummer mit führenden Nullen auf 3 Stellen | `001`, `002` |
| `{total}` | Anzahl der Dateien in der Gruppe | `24` |
| `{series}`, `{issue}`, `{title}`, `{volume}`, `{year}`, `{publisher}`, … | **bisheriger** Wert dieses Feldes in der jeweiligen Datei (alle Felder der Umbenennen-Vorlagen) | `{series} Annual` |
| `{filename}` | Dateiname ohne Endung | `X-Men 042 (1991)` |
| `{ext}` | Endung | `cbz` |
| `{folder}` | Name des Ordners, in dem die Datei liegt | `X-Men` |
| `{share}` | Name der Freigabe | `Comics` |
| `{fn.series}`, `{fn.issue}`, `{fn.year}`, `{fn.volume}`, `{fn.title}`, … | Ergebnis des **Dateinamen-Parsers** für diese Datei | `{fn.issue}` → `42` |
| `{{` `}}` | geschweifte Klammer als normales Zeichen | |

Zusätzlich funktionieren die Umwandlungen der Umbenennen-Vorlagen, z. B. `{series!u}` für
GROSSBUCHSTABEN, und die Ersatzwerte bei leeren Feldern, z. B. `{title-Ohne Titel}`.

**Wichtig:** Alle Variablen beziehen sich auf den Stand **vor** der Bearbeitung. Setzt man z. B.
Serie = `Neue Serie` und Titel = `{series} Teil {n}`, steht im Titel die alte Serie. So hängt das
Ergebnis nicht davon ab, in welcher Reihenfolge ComicBäqqer die Felder verarbeitet. Braucht man den
neuen Wert, schreibt man ihn einfach direkt hin.

**Einstellungen für `{n}`** (erscheinen, sobald ein Feld `{n}` enthält):

* **Start** (Standard 1) und **Schritt** (Standard 1). Beispiel: Start 25 ergibt 25, 26, 27, …
* **Reihenfolge**, Standard ist die Reihenfolge, die aktuell in der Liste angezeigt wird:
  - aktuelle Listen-Sortierung
  - Dateiname (natürliche Sortierung: 2 vor 10)
  - Erscheinungsdatum (Jahr/Monat/Tag aus den Tags)
  - bisherige Nummer
  - eigene Projekt-Reihenfolge (nur im Projekt)
* **Neu beginnen** je Ordner oder je Serie (bisheriger Wert), sonst durchgehend. Damit lassen
  sich in einem ordnerübergreifenden Projekt mehrere Serien in einem Rutsch nummerieren.

### 4. Vorschau

Vor dem Anwenden erscheint immer eine **Vorschau-Tabelle**:

* Pro Datei eine Zeile mit der Position in der Reihenfolge, dem Dateinamen und für jedes geänderte
  Feld „alt → neu“. Unveränderte Werte sind ausgegraut.
* Die Reihenfolge lässt sich hier noch umsortieren; `{n}` wird live neu berechnet.
* Einzelne Dateien lassen sich per Checkbox ausnehmen.
* **Prüfung pro Datei:** ungültige Ergebnisse werden rot markiert, z. B. Jahr = `abc`, Monat = `13`,
  31. Februar, ein unbekanntes Feld `{serie}` (Tippfehler) oder ein regulärer Ausdruck mit
  Syntaxfehler. Solche Dateien werden nicht geschrieben, solange der Fehler besteht. Zahlenfelder
  werden streng geprüft: `1,5` wird nicht still zu `15` (Bug SRC-16 des Originals).
* Schreibgeschützte Dateien, Dateien in Nur-Lesen-Freigaben und CBR-Dateien werden markiert. CBR
  wird nur nach Bestätigung der Konvertierung nach CBZ beschrieben, siehe Plan 1.

### 5. Anwenden

* Läuft als Hintergrund-Job mit Fortschritt und Abbruch. Jede Datei wird atomar und verifiziert
  geschrieben (KI-REQ-02). Fehler bei einer Datei halten den Rest nicht auf (KI-REQ-03).
* Das Ergebnis pro Datei steht in der Liste bzw. im Projekt. „Fehlgeschlagene erneut“ ist ein Klick.

### 6. Rückgängig machen

* Vor dem Schreiben sichert ComicBäqqer die bisherigen Metadaten jeder Datei als **Rückgängig-Journal**
  in `<DataDirectory>/undo/<Job-ID>/`. Dazu gehört auch die ursprüngliche `ComicInfo.xml`
  byte-genau, inklusive fremder Elemente.
* „Rückgängig“ beim Job stellt alle Dateien wieder her. Wurde eine Datei seither erneut geändert
  (Größe/mtime abweichend), fragt ComicBäqqer vorher nach.
* Das Journal wird nach einer einstellbaren Zeit (Standard 30 Tage) bzw. ab einer maximalen Größe
  automatisch aufgeräumt.

### 7. Vorlagen

Eine Massenbearbeitung, also alle Feldmodi und Werte mit Variablen, lässt sich als **Vorlage**
unter einem Namen speichern, z. B. „Durchnummerieren ab 1“ oder „Verlag Carlsen + Sprache de“,
und später mit einem Klick wieder laden.

## Beispiele

| Aufgabe | Eingabe |
|---|---|
| 12 markierte Hefte durchnummerieren | Nummer = `{n}` (Reihenfolge: Dateiname) → 1 … 12 |
| Fortsetzung ab Heft 25 | Nummer = `{n}`, Start = 25 → 25 … 36 |
| Nummer mit führenden Nullen | Nummer = `{n:03}` → 001, 002, … |
| Gesamtzahl der Ausgaben eintragen | Anzahl = `{total}` |
| Titel aus Serie und laufender Nummer | Titel = `{series} – Teil {n} von {total}` |
| Nummer aus dem Dateinamen übernehmen | Nummer = `{fn.issue}` |
| Verlag und Sprache für alle setzen | Verlag = `Carlsen`, Sprache = `de` (ohne Variablen: alle gleich) |
| Genre ergänzen, ohne andere zu verlieren | Genres → Hinzufügen `Superhelden` |
| Tippfehler in allen Serien korrigieren | Serie → Suchen & Ersetzen `Xmen` → `X-Men` |
| Story-Arc-Nummern pro Serie | Story-Arc-Nr. = `{n}`, „Neu beginnen je Serie“ |

## Technische Umsetzung

* **Modell (Core):** `BulkEditSpec` mit einer Liste von `FieldEdit { Field, Mode, Value, Find,
  Replace, IsRegex, ListItems, Credits }` und `CounterOptions { Start, Step, Order, RestartPer }`.
  Es ist serialisierbar (für Vorlagen und das Job-Protokoll).
* **Auswertung (Core):** `BulkEditEvaluator` nutzt die **Template-Engine des Renamers**
  (gleicher Parser, gleiche Konvertierungen), aber im Modus „Wert“ statt „Dateiname“. Die
  Bereinigung für Dateinamen (unerlaubte Zeichen, Smart Cleanup) entfällt hier, und unbekannte
  Felder sind ein **Fehler** statt Literaltext (behebt SRC-06 auch hier). Der Variablenkontext
  einer Datei setzt sich zusammen aus:
  - einer **Kopie** der bisherigen Metadaten,
  - den Datei-Infos (`filename`, `ext`, `folder`, `share`),
  - dem Ergebnis des Dateinamen-Parsers (`fn.*`) und
  - `n`/`total`.
  Das Ergebnis ist pro Datei eine neue Metadaten-Instanz plus eine Liste von Prüffehlern. Die
  Auswertung ist rein, ohne I/O, und damit vollständig unit-testbar.
* **Anwenden (Tagging):** `IBulkEditService.PreviewAsync(files, spec)` liefert die Vorschauzeilen.
  `ApplyAsync(files, spec, …)` läuft als Job über den `TaggingService` (dieselbe
  Schreib-/Verifikationslogik wie überall, KI-REQ-01: explizite Benutzerwerte gewinnen immer) und
  schreibt das Rückgängig-Journal.
* **UI (Web):** Der Metadaten-Editor bekommt den Massenbearbeitungs-Modus (Feld-Modi,
  ‹verschiedene›, {x}-Menü, Zähler-Optionen). Dazu kommt der Dialog „Vorschau Massenbearbeitung“
  sowie die Funktionen „Rückgängig“ und „Vorlagen“.
* **Auswirkungen auf das Grundgerüst:** neue Verträge `BulkEditSpec`, `BulkEditEvaluator`,
  `IBulkEditService`, `IUndoJournal`, `IBulkEditPresetStore`. Der Renamer-Template-Parser wird als
  eigenständige, wiederverwendbare Komponente (`TemplateEngine`) angelegt.

## Tests

* Evaluator: `{n}` mit Start/Schritt/Neustart je Ordner/Serie, alle Reihenfolgen,
  `{n:03}`, `{total}`, Feldvariablen (alter Wert!), `{fn.*}`, unbekannte Variable → Fehler,
  `{{ }}`, Konvertierungen, Ersatzwerte bei leeren Feldern.
* Modi: Setzen/Leeren/Suchen & Ersetzen (Text und Regex, ungültige Regex → Fehler), Listen
  Ersetzen/Hinzufügen/Entfernen ohne Duplikate, Mitwirkende hinzufügen/entfernen.
* Prüfung: Jahr/Monat/Tag/Zahlen streng, Datumsgültigkeit.
* Service: Vorschau entspricht exakt dem, was geschrieben wird; Teilfehler; Abbruch; Rückgängig
  inklusive Erkennung zwischenzeitlicher Änderungen.
* bUnit: ‹verschiedene›-Anzeige, nur angefasste Felder werden geändert, {x}-Menü, Live-Vorschau.
