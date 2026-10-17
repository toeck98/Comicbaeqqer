# Plan 9 – Ablage in die Bibliothek, Serienzusatz beim Auto-Tag, weitere Tag-Formate

## 9.1 Download-Ordner und Zielordner (Bibliothek)

**Ziel:** Neue Comics landen in einem oder mehreren **Download-Ordnern**. Dort werden sie bearbeitet (Auto-Tag,
Massenbearbeitung, Bildbereinigung …). Ist eine Serie fertig, verschiebt ein Knopfdruck sie **an die richtige Stelle
im Zielordner** (der Bibliothek).

**Ordnerrollen** (Einstellungen → „Ablage“, serverweit):
* **Download-Ordner:** beliebig viele, jeweils ein Ordner innerhalb einer Freigabe (Auswahl über den Ordnerdialog).
* **Zielordner (Bibliothek): genau einer pro Kategorie.** Kategorien sind vorerst **Comic** und **Manga**. Die
  Kategorie einer Datei ergibt sich aus dem Feld „Manga“ (Ja oder Ja und rechts-nach-links → Manga, sonst Comic).
  In der Vorschau lässt sie sich pro Datei oder Serie umstellen. Weitere Kategorien sind später möglich; die Datenstruktur ist
  darauf ausgelegt.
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
* **Schalter „Nach Auto-Tag in Bibliothek verschieben“** (Standard **aus**). Er verhält sich wie die übrigen
  Auto-Tag-Schalter: im Auto-Tag-Dialog sichtbar, Vorgabe aus den Einstellungen, pro Lauf änderbar. Verschoben werden nur
  Dateien mit Status „Erfolg“, die die Bereitschaftsprüfung bestehen; die Ergebnisliste zeigt Quelle und Ziel.

**Symbole im Explorer:**
* Hinter dem Namen eines Download-Ordners ein **Download-Symbol** (Pfeil nach unten in eine Ablage), hinter den
  Zielordnern ein **Bibliotheks-Symbol** (Bücherregal) bzw. für Manga ein eigenes Symbol (aufgeschlagenes Buch). Der
  Tooltip nennt die Kategorie.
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

## 9.3 Tag-Formate wie in ComicTagger: Comic Rack, Comic Info XML, ComicBookLover

ComicTagger bietet je nach Version diese Formate an (Bildschirmfotos vom 17.10.2026):
* **Comic Rack** (Id `cr`): `ComicInfo.xml` im Archiv nach dem **klassischen ComicRack-Schema** (ComicInfo 2.0).
* **Comic Info XML** (Id `cix`): ebenfalls `ComicInfo.xml`, aber nach dem **neueren Anansi-Schema ComicInfo 2.1**
  (zusätzlich u. a. Tags, GTIN, Translator, StoryArcNumber, MainCharacterOrTeam, Review, Seiten-`Key`).
* **ComicBookLover** (Id `cbl`, früher `cbi`): JSON im **Archivkommentar** der ZIP-Datei
  (`{"appID": …, "lastModified": …, "ComicBookInfo/1.0": { … }}`).

**Heutiger Stand in ComicBäqqer:** Es gibt ein ComicInfo-Format, das die 2.1-Elemente schreibt (also eher „Comic Info
XML“), aber unter der Id `cr` läuft. ComicBookLover fehlt.

**Umsetzung:**
* **Comic Rack und Comic Info XML als zwei Profile desselben Lesers/Schreibers**, weil beide dieselbe Datei
  `ComicInfo.xml` benutzen:
  * `cr` schreibt nur Elemente des ComicRack-Schemas (2.0), gültig gegen `ComicInfo-2.0.xsd`. Werte, die dieses Schema
    nicht kennt, werden nicht geschrieben (Hinweis im Editor: Feld ausgegraut). Vorhandene 2.1-Elemente bleiben in der Datei
    erhalten (fremde Elemente werden nie gelöscht).
  * `cix` schreibt alle Elemente nach 2.1, gültig gegen `ComicInfo-2.1.xsd`.
  * Sind **beide angehakt**, wird eine einzige Datei nach 2.1 geschrieben (2.1 enthält 2.0 vollständig). Der Editor zeigt
    den Hinweis „Comic Rack und Comic Info XML teilen sich ComicInfo.xml, es wird nach 2.1 geschrieben“.
  * Beim Lesen liefern beide denselben Inhalt; die Dateiliste zeigt „CR/CIX“.
  * **Standard für neue Installationen:** Schreiben `cix`, Lesen `cix` + `cbl` (Overlay). Vorhandene Einstellungen mit `cr`
    bleiben, wie sie sind.
* **ComicBookLover** (`cbl`): Lesen aus dem Archivkommentar (ZIP; RAR über 7-Zip), Schreiben nur in ZIP/CBZ über die
  vorhandene atomare Zip-Schreiblogik.
  * Grundlage ist die Referenz aus ComicTagger 1.5.5 (`reference/comictagger-1.5.5/comicbookinfo.py`). Sie wird mit dem
    **offiziellen ComicBookInfo-Format** abgeglichen; der umsetzende Agent darf dafür die öffentliche Formatbeschreibung
    (Archiv der ursprünglichen ComicBookInfo-Wiki-Seite) nachlesen. Abweichungen zwischen Referenz und offiziellem Format
    werden dokumentiert, das offizielle Format hat Vorrang.
  * Bekannte Fehler der Referenz, die **nicht** übernommen werden: leere Werte werden trotzdem geschrieben (fehlerhafte
    Bedingung in `assign`), `lastModified` ohne Zeitzone, fester `appID` „ComicTagger/1.0.0“ (bei uns „ComicBäqqer/<Version>“),
    Tags als ungeordnete Menge (bei uns stabile Reihenfolge), Nummer und Bewertung im falschen Typ (Nummer als Text, damit
    „1.MU“ oder „½“ erhalten bleiben), Absturz bei fehlendem Schlüssel `ComicBookInfo/1.0`.
  * Ein Archivkommentar, der kein ComicBookInfo enthält, wird nie überschrieben, ohne zu fragen. Beim Schreiben nur von
    ComicInfo bleibt er unverändert erhalten. Kodierung wie bisher (UTF-8 bzw. Codepage, SRC-09).
* **Formatauswahl** im Editor und in den Einstellungen: Mehrfachauswahl wie im Bild („Write Tags: Comic Rack, Comic Info XML“),
  Lesereihenfolge mit Overlay. Die Spalte „Tags“ in der Dateiliste zeigt, welche Formate eine Datei enthält.
* **Tags kopieren** zwischen den Formaten mit Hinweis, welche Felder das Ziel nicht kennt.
* **CoMet** wird nicht umgesetzt; es kommt in deinen ComicTagger-Versionen nicht vor. Die Referenz `comet.py` liegt nur für
  den Fall bereit, dass es später gebraucht wird.

## Pakete

| Paket | Inhalt | benötigt |
|---|---|---|
| D1 | Ordnerrollen (Download-Ordner, Zielordner je Kategorie Comic/Manga), Einstellungen „Ablage“, Symbole im Baum/Breadcrumb/Ordnerdialog, Schnellsprung | Plan 8 L1 (Aktionskatalog) für die Einträge |
| D2 | „In Bibliothek verschieben“: Ablage-Vorlage, Vorschau mit Bereitschaftsprüfung und Konflikten, Job (laufwerksübergreifend prüfendes Kopieren), Rücknahme, leere Ordner entfernen, optional nach Auto-Tag | D1 |
| S1 | Seriennamen-Vorlage beim Auto-Tag und Übernehmen, Merken pro Ordner/Projekt, Zusatz-Erkennung für die Suche | – |
| F1 | Profile Comic Rack (2.0) und Comic Info XML (2.1) für ComicInfo.xml, Formatauswahl mit Mehrfachauswahl, Tags-Spalte | – |
| F2 | ComicBookLover lesen/schreiben (Archivkommentar), Abgleich mit dem offiziellen Format, Kopierhinweis | F1 |
| R8 | Review und Browsertest (Download → Auto-Tag mit Zusatz → Bibliothek; Formate) | alle |

Zusammen mit Plan 8 in Runden mit zwei Agenten: L1 + L3, L2 + L4, R7 + S1, D1 + F1, D2 + F2, R8.

## Entscheidungen (17.10.2026)

1. Formate laut Bildschirmfotos: **Comic Rack**, **Comic Info XML** und **ComicBookLover**; CoMet entfällt.
2. Die Referenzdateien aus ComicTagger 1.5.5 wurden geladen (`reference/comictagger-1.5.5/`, nicht im Repository). Abgleich mit
   dem offiziellen ComicBookInfo-Format ist erwünscht.
3. **Ein Zielordner pro Kategorie**, vorerst Comic und Manga.
4. **Automatisch nach Auto-Tag verschieben** als Schalter, Standard aus, wie die anderen Auto-Tag-Schalter.
