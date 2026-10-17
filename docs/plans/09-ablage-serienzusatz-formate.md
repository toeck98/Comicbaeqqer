# Plan 9 – Ablage in die Bibliothek, Serienzusatz beim Auto-Tag, weitere Tag-Formate

## 9.1 Download-Ordner und Zielordner (Bibliothek)

**Ziel:** Neue Comics landen in einem oder mehreren **Download-Ordnern**. Dort werden sie bearbeitet (Auto-Tag,
Massenbearbeitung, Bildbereinigung …). Ist eine Serie fertig, verschiebt ein Knopfdruck sie **an die richtige Stelle
im Zielordner** (der Bibliothek).

**Ordnerrollen** (Einstellungen → „Ablage“, serverweit):
* **Download-Ordner:** beliebig viele, jeweils ein Ordner innerhalb einer Freigabe (Auswahl über den Ordnerdialog).
* **Zielordner (Bibliothek):** einer als Standard. Optional weitere, z. B. „Manga“ und „Comics“, mit einer einfachen
  Zuordnungsregel („wenn Manga = Ja, dann Zielordner Manga“, „wenn Verlag = Carlsen …“). Ohne Regel gilt der
  Standard-Zielordner.
* Zielordner müssen in einer beschreibbaren Freigabe liegen. Das wird beim Speichern geprüft.

**Ablagestruktur:** Eine Vorlage bestimmt Unterordner und Dateiname im Zielordner. Es ist dieselbe Vorlagensprache wie beim
Umbenennen, z. B. `{publisher}/{series} ({volume})/{series} #{issue:03} ({year})`. Standard ist die Umbenennen-Vorlage
der Einstellungen mit „Verschieben“-Ordnerteil; eine eigene Ablage-Vorlage ist möglich.

**Bedienung:**
* Knopf und Kontextmenü-Eintrag **„In Bibliothek verschieben“** (Gruppe „Datei“, Aktionskatalog aus Plan 8) für:
  Auswahl, einen Ordner im Download-Bereich („Serie fertig – in Bibliothek verschieben“), ein Projekt.
* **Vorschau** vor dem Verschieben: je Datei Quelle → Ziel (Freigabe/Ordner/Dateiname), gruppiert nach Serie.
  Warnungen und Kennzeichen:
  * **Nicht bereit:** Pflichtfelder fehlen (einstellbar, Standard: Serie, Nummer; optional Comic-Vine-ID, Jahr, Verlag).
    Solche Dateien sind standardmäßig abgewählt.
  * **Ziel existiert:** Ist es dieselbe Datei (gleicher Hash), wird es als Dublette gemeldet und die Quelle
    angeboten, in den Papierkorb zu gehen. Ist es eine andere Datei, stehen „Überspringen“, „Mit Zusatz (1) ablegen“ und
    „Vorhandene Datei in den Papierkorb und ersetzen“ zur Wahl; Standard ist „Überspringen“.
  * Name zu lang, ungültige Zeichen, Ziel in Nur-Lesen-Freigabe.
* **Ausführen** als Hintergrund-Job mit Ergebnis je Datei:
  * Ziel und Quelle auf demselben Laufwerk: Verschieben.
  * Auf verschiedenen Laufwerken oder Netzlaufwerken: Kopieren, Prüfen (Größe und Prüfsumme), dann die Quelle
    entfernen. Bei einem Fehler bleibt die Quelle unverändert.
  * Projekte, Index und Änderungsprotokoll folgen über das Ereignis „Datei verschoben“. Der Vorgang lässt sich über
    das Änderungsprotokoll zurücknehmen (zurück an den alten Ort).
  * **Leere Download-Unterordner** werden danach entfernt (Schalter, Standard an). Zugehörige Begleitdateien im
    Serienordner (z. B. `cover.jpg`, `series.json`) werden auf Wunsch mitgenommen (Schalter, Standard aus).
* **Optional (Schalter, Standard aus):** nach erfolgreichem Auto-Tag mit hoher Sicherheit automatisch in die
  Bibliothek verschieben. Immer mit Ergebnisliste.

**Symbole im Explorer:**
* Hinter dem Namen eines Download-Ordners ein **Download-Symbol** (Pfeil nach unten in eine Ablage), hinter dem
  Zielordner ein **Bibliotheks-Symbol** (Bücherregal). Bei mehreren Zielordnern trägt der Tooltip den Namen.
* Die Symbole erscheinen im Freigaben-Baum, in der Breadcrumb und im Ordnerauswahldialog, jeweils mit Tooltip
  („Download-Ordner“, „Zielordner: Comics“).
* Unterordner eines Download-Ordners erhalten das Symbol nicht, damit es übersichtlich bleibt. Eine schwache
  Hintergrundfarbe kennzeichnet aber den Download-Bereich.
* Der eingeklappte Explorer (Plan 8.4) bekommt zwei Schnellsprung-Symbole „Downloads“ und „Bibliothek“.

## 9.2 Zusatz am Seriennamen beim Auto-Tag

**Ziel:** Beim Auto-Tag (und beim manuellen Übernehmen eines Online-Treffers) automatisch etwas an den Seriennamen
anhängen, z. B. die Sprache „ (DE)“, den Verlag „ [Panini]“ oder das Startjahr „ (2011)“.

* **Einstellung „Seriennamen-Vorlage“** (Einstellungen → Auto-Tag, und als Option im Auto-Tag-Dialog überschreibbar):
  * Standard ist leer, dann bleibt der Name, wie er von Comic Vine kommt.
  * Die Vorlage nutzt dieselbe Syntax wie die Massenbearbeitung. Die Variable `{series}` ist dabei der Serienname von
    Comic Vine, z. B. `{series} (DE)`, `{series} [{publisher}]` oder `{series} ({volume_start_year})`.
  * Die einfache Variante „Text anhängen“ ist eine Kurzform davon: Eingabe ` (DE)` ergibt `{series} (DE)`.
* **Merken pro Ordner/Projekt** wie bei der Volume-ID (Plan 5). Ein Download-Ordner mit deutschen Ausgaben bekommt so
  dauerhaft „ (DE)“.
* **Kein doppeltes Anhängen:** Endet der Name schon mit dem Zusatz, wird nichts angehängt.
* **Suche nicht verfälschen:** Für die Suche bei Comic Vine wird der Zusatz aus vorhandenen Seriennamen wieder entfernt.
  Aus „Spider-Man (DE)“ wird also die Suche „Spider-Man“, sonst fände Auto-Tag beim zweiten Durchlauf nichts mehr.
  Dafür merkt sich ComicBäqqer die verwendete Vorlage und kann den Zusatz zuverlässig erkennen.
* Die Vorschau im Auto-Tag-Prüfdialog zeigt den endgültigen Namen. Der Zusatz erscheint im Änderungsprotokoll wie
  jede andere Änderung.
* **Später möglich:** dieselbe Vorlagenmöglichkeit für andere Felder (z. B. Titel), nicht Teil dieses Plans.

## 9.3 Weitere Tag-Formate: ComicBookLover (ComicBookInfo) und CoMet

**Stand:** ComicBäqqer liest und schreibt **ComicInfo.xml** (ComicRack-Format, in ComicTagger „CR“ bzw. früher
„CIX“). Ältere ComicTagger-Versionen konnten zusätzlich:
* **ComicBookLover / ComicBookInfo („CBL“, „CBI“):** JSON im **Archivkommentar** einer ZIP-Datei
  (`{"appID": …, "lastModified": …, "ComicBookInfo/1.0": { series, title, publisher, publicationMonth,
  publicationYear, issue, numberOfIssues, volume, numberOfVolumes, rating, genre, language, country,
  credits:[{person, role, primary}], tags:[…], comments }}`).
* **CoMet:** eine Datei `CoMet.xml` im Archiv.
In der aktuellen ComicTagger-Version (Referenz in `reference/`) sind beide nicht mehr eingebaut. Sie wurden in Plugins
ausgelagert, deshalb gibt es dafür noch keine Spezifikation in `docs/spec/`.

**Umsetzung:**
* **Formate als eigene Bausteine** (`IMetadataFormat`), wie ComicInfo: `ComicBookInfoFormat` (Id `cbi`) und optional
  `CoMetFormat` (Id `comet`). Die Einstellungen kennen diese Ids bereits (Altwerte `cbi`, `comet`).
* **Lesen:** in allen Formaten, die ein Archiv lesen kann.
  * ComicBookInfo steht im ZIP-Kommentar; bei RAR wird der Archivkommentar über 7-Zip gelesen.
  * CoMet wird als Datei im Archiv gelesen.
* **Schreiben:** ComicBookInfo nur in ZIP/CBZ, weil nur dort der Kommentar ohne Fremdwerkzeug atomar geschrieben werden
  kann (vorhandene Zip-Schreiblogik); CoMet in allen beschreibbaren Formaten.
* **Lese-/Schreibformat-Auswahl** im Editor und in den Einstellungen (gibt es schon): mehrere Formate gleichzeitig
  schreiben, Lesereihenfolge und Zusammenführen (ComicTagger-Verhalten „Overlay“), Anzeige, welche Formate eine Datei
  enthält (Spalte „Tags“ in der Dateiliste zeigt z. B. „CIX, CBI“).
* **Felder, die ein Format nicht kennt,** werden im Editor ausgegraut, wenn nur dieses Format geschrieben wird (wie
  schon für ComicInfo). Beim Kopieren zwischen Formaten („Tags kopieren“) gibt es einen Hinweis auf verlorene Felder.
* **Robustheit:** Ein beschädigter oder fremder ZIP-Kommentar wird nie überschrieben, ohne zu fragen. Ein Kommentar,
  der kein ComicBookInfo ist, bleibt erhalten, falls nur ComicInfo geschrieben wird. Die Kodierung des Kommentars wird
  wie bisher korrekt behandelt (UTF-8 / Codepage, SRC-09).
* **Spezifikation:** Für eine genaue Umsetzung (Feldzuordnung, Rollen, Sonderfälle) wäre die Quelle aus
  ComicTagger 1.5.x (`comicapi/comicbookinfo.py`, `comicapi/comet.py`, Apache-2.0) die beste Vorlage. Sie ist nicht in
  `reference/`. Dafür bitte ich um deine Erlaubnis, den Quelltext der Version 1.5.5 von GitHub zu holen (zwei kleine
  Python-Dateien, nur als Referenz, nicht ausgeführt). Ohne diese Dateien wird nach dem öffentlich dokumentierten
  ComicBookInfo-Format umgesetzt.

## Pakete

| Paket | Inhalt | benötigt |
|---|---|---|
| D1 | Ordnerrollen (Download/Ziel, Regeln), Einstellungen „Ablage“, Symbole im Baum/Breadcrumb/Ordnerdialog, Schnellsprung | Plan 8 L1 (Aktionskatalog) für die Einträge |
| D2 | „In Bibliothek verschieben“: Ablage-Vorlage, Vorschau mit Bereitschaftsprüfung und Konflikten, Job (laufwerksübergreifend prüfendes Kopieren), Rücknahme, leere Ordner entfernen, optional nach Auto-Tag | D1 |
| S1 | Seriennamen-Vorlage beim Auto-Tag und Übernehmen, Merken pro Ordner/Projekt, Zusatz-Erkennung für die Suche | – |
| F1 | ComicBookInfo lesen/schreiben inkl. Formatauswahl, Tags-Spalte, Kopierhinweis | – |
| F2 | CoMet lesen/schreiben | F1 |
| R8 | Review und Browsertest (Download → Auto-Tag mit Zusatz → Bibliothek; Formate) | alle |

Zusammen mit Plan 8 in Runden mit zwei Agenten: L1 + L3, L2 + L4, R7 + S1, D1 + F1, D2 + F2, R8.

## Offene Fragen an dich

1. **ComicInfo XML:** Gemeint ist vermutlich ComicInfo.xml, das ist bereits umgesetzt. Oder meintest du **CoMet**? Es
   wird in ComicTagger als drittes Format geführt und ist hier optional als F2 eingeplant. Brauchst du es?
2. **Erlaubnis:** Darf ich die beiden Referenzdateien aus ComicTagger 1.5.5 (`comicbookinfo.py`, `comet.py`) von GitHub
   herunterladen?
3. **Mehrere Zielordner** mit Regeln (z. B. Manga getrennt), oder reicht ein Zielordner?
4. **Automatisch verschieben nach Auto-Tag:** gewünscht (als Schalter) oder immer nur per Knopfdruck?
