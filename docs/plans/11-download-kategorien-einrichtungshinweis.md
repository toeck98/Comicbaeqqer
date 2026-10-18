# Plan 11 – Kategorien für Download-Ordner und Einrichtungshinweis

## Ausgangslage (Stand 18.10.2026)

* Download-Ordner und Zielordner (Plan 9.1) werden in der App unter *Einstellungen → Ablage* festgelegt und in der `settings.json`
  gespeichert. Ist nichts eingerichtet, sieht man im Explorer **keinen** Hinweis; die Aktionen sind nur ausgegraut.
* Download-Ordner haben **keine Kategorie**. Beim Verschieben ergibt sich die Zielbibliothek (Comic oder Manga) für jede Datei aus
  dem Feld „Manga“ der Metadaten. Das lässt sich nur in der Vorschau pro Datei ändern.

## 11.1 Drei Kategorien für Download-Ordner: Allgemein, Comic, Manga

**Neue Eigenschaft:** Jeder Download-Ordner hat eine Kategorie:

| Kategorie | Bedeutung | Verhalten beim Verschieben |
|---|---|---|
| **Comic** | Hier landen ausschließlich Comics | geht **automatisch** in die Comic-Bibliothek, ohne Rückfrage |
| **Manga** | Hier landen ausschließlich Mangas | geht **automatisch** in die Manga-Bibliothek, ohne Rückfrage |
| **Allgemein** | gemischt oder unklar | es wird **vor dem Verschieben gefragt**, in welche Bibliothek |

**Regeln im Einzelnen:**
* Bei Comic- und Manga-Download-Ordnern bestimmt der **Ordner** die Bibliothek, nicht das Feld „Manga“. Die Datei muss also
  nicht vollständig getaggt sein, damit sie richtig einsortiert wird.
* **Abweichung wird gemeldet, nicht blockiert:** Steht in einer Datei aus einem Comic-Ordner im Feld „Manga“ der Wert „Ja“ (oder
  umgekehrt), zeigt die Vorschau eine Warnung „Metadaten sagen Manga, Ordner ist Comic“. Der Benutzer kann pro Datei die Bibliothek
  ändern; ohne Eingriff gilt die Kategorie des Ordners.
* **Allgemein:** Beim Start von „In Bibliothek verschieben“ (Auswahl, Ordner „Serie fertig“, Projekt) erscheint zuerst die Frage
  **„In welche Bibliothek?“** mit den Auswahlmöglichkeiten
  * *Comic-Bibliothek* (alle Dateien dieser Gruppe),
  * *Manga-Bibliothek* (alle Dateien dieser Gruppe),
  * *Nach Feld „Manga“ automatisch zuordnen* (bisheriges Verhalten, Dateien ohne Angabe gelten als Comic),
  * dazu das Kästchen *„Auswahl für diesen Download-Ordner merken“*. Das merkt sich nur die Vorbelegung der Frage. Die Frage
    erscheint trotzdem jedes Mal, denn Allgemein soll nie ungefragt verschieben.
  Danach folgt die bekannte Vorschau, in der die Bibliothek je Datei weiter änderbar ist.
* **Gemischte Auswahl:** Enthält die Auswahl Dateien aus mehreren Download-Ordnern, gilt für jede Datei die Kategorie ihres Ordners.
  Gefragt wird nur für die Dateien aus Allgemein-Ordnern, und zwar **einmal** für alle gemeinsam. Dateien außerhalb jedes Download-Ordners
  (z. B. in einem Projekt über mehrere Ordner) werden wie Allgemein behandelt.
* **Nach Auto-Tag verschieben (Schalter, Standard aus):**
  * Dateien aus Comic- und Manga-Ordnern werden nach erfolgreichem Auto-Tag automatisch in die passende Bibliothek verschoben, wenn
    der Schalter an ist.
  * Dateien aus Allgemein-Ordnern können nicht mitten im Lauf eine Rückfrage auslösen. Deshalb zeigt der Auto-Tag-Dialog bei
    eingeschaltetem Schalter und solchen Dateien in der Auswahl eine **Pflichtauswahl** „Bibliothek für allgemeine Dateien“:
    *Comic*, *Manga*, *Nach Feld „Manga“* oder *Nicht verschieben* (Standard). Die Auswahl gilt nur für diesen Lauf.
* **Bestehende Einstellungen:** Alle bereits eingetragenen Download-Ordner werden beim ersten Laden zu **Allgemein**. Das ist die
  vorsichtige Wahl, es wird nichts ungefragt verschoben. Neu ist damit nur die Rückfrage, die es bisher nicht gab.

**Einstellungen (*Einstellungen → Ablage*):**
* Jeder Download-Ordner hat ein Auswahlfeld **Kategorie** (Allgemein / Comic / Manga). Neue Ordner starten mit Allgemein.
* **Prüfung beim Speichern:**
  * Ein Comic-Download-Ordner ohne Comic-Zielordner (bzw. Manga ohne Manga-Zielordner) wird **nicht abgelehnt**, aber mit einer Warnung
    angezeigt: „Für die Kategorie Comic ist kein Zielordner festgelegt. Verschieben ist erst möglich, wenn einer festgelegt ist.“
  * Ein Ordner kann nur eine Kategorie haben; derselbe Ordner darf nicht zweimal als Download-Ordner eingetragen sein.
  * Die bisherigen Prüfungen bleiben (Freigabe vorhanden, Ziel beschreibbar, kein Überlappen von Download- und Zielordnern).
* **Reihenfolge der Regeln:** Ein Ordner innerhalb eines Download-Ordners gehört zu dessen Kategorie. Sind Download-Ordner ineinander
  verschachtelt, gilt der **tiefer liegende (genauere)**. So kann z. B. der Allgemein-Ordner `Downloads` einen Unterordner
  `Downloads/Manga` als Manga-Ordner haben.

**Darstellung im Explorer:**
* **Das Symbol ersetzt das Ordnersymbol.** Es steht nicht mehr hinter dem Namen (so war es in Plan 9), sondern **an der Stelle des
  gelben Ordners vor dem Namen**. Das gilt für Download-Ordner und für Zielordner und überall dort, wo Ordner mit Symbol erscheinen:
  Freigaben-Baum, Ordnerliste, Breadcrumb und Ordner-Dialog. Vorschlag für die Symbole (die Umsetzung wählt passende MudBlazor-Symbole):

  | Ordnerrolle | Symbol (Vorschlag) | Farbe |
  |---|---|---|
  | Download-Ordner, **Allgemein** | Eingangskorb mit Pfeil (Inbox) | neutral grau-blau |
  | Download-Ordner, **Comic** | Eingangskorb mit Comic-Akzent (z. B. Download-Symbol in der Comic-Farbe) | blau |
  | Download-Ordner, **Manga** | wie Comic, in der Manga-Farbe | orange |
  | Zielordner **Comic** | Bücherregal (Library Books) | blau |
  | Zielordner **Manga** | aufgeschlagenes Buch (Menu Book) | orange |

  Die Kategorien unterscheiden sich also durch **Form und Farbe**, nicht nur durch die Farbe (auch für Menschen mit Farbsehschwäche
  erkennbar). Download- und Zielordner derselben Kategorie teilen die Farbe, damit man die Zugehörigkeit sieht.
* **Normale Ordner** behalten das gewohnte Ordnersymbol, auch **Unterordner** eines Download- oder Zielordners. Das Sondersymbol steht
  nur am Ordner, dem die Rolle zugewiesen ist.
* **Geöffnet/geschlossen:** Beim normalen Ordnersymbol zeigt der Wechsel zwischen geschlossenem und offenem Ordner den Zustand an. Beim
  Sondersymbol bleibt das Symbol gleich; der Zustand ist am Pfeil des Baums erkennbar. Auch die Auswahl (Hervorhebung der Zeile) bleibt
  wie bei jedem Ordner.
* **Tooltip und Screenreader-Text** nennen die Rolle: „Download-Ordner (Comic)“, „Download-Ordner (Manga)“, „Download-Ordner
  (Allgemein, es wird beim Verschieben gefragt)“, „Zielordner Comic“, „Zielordner Manga“. Da das Symbol allein keinen Text trägt, steht
  der Hinweis zusätzlich als `aria-label`.
* Der Download-Bereich behält den leichten **Hintergrundton** aus Plan 9, damit man auch die Unterordner dem Bereich zuordnen kann.
* **Eingeklappter Explorer:** Die Schnellsprung-Symbole „Downloads“ und „Bibliothek“ verwenden dieselben Symbole.

## 11.2 Hinweis im Explorer, wenn die Ablage nicht eingerichtet ist

**Banner oben im Explorer** (und in der Projektansicht), nur wenn Freigaben konfiguriert sind. Ohne Freigaben hat der bestehende Hinweis
„Keine Freigaben konfiguriert“ Vorrang. Der Text hängt vom Zustand ab; es wird immer der **erste zutreffende** Fall angezeigt:

| Zustand | Text (Kurzfassung) |
|---|---|
| keine Download-Ordner und keine Zielordner | „Die Ablage ist noch nicht eingerichtet. Lege Download-Ordner und Zielordner fest, dann kannst du fertige Serien per Knopfdruck in die richtige Bibliothek verschieben.“ |
| Download-Ordner vorhanden, aber kein Zielordner | „Es ist kein Zielordner (Bibliothek) festgelegt. Das Verschieben ist erst möglich, wenn du einen festlegst.“ |
| Zielordner vorhanden, aber kein Download-Ordner | „Es ist kein Download-Ordner festgelegt. Du kannst trotzdem Dateien auswählen und verschieben; Download-Ordner erleichtern das Einsortieren.“ (Hinweisstufe niedrig, Info statt Warnung) |
| Comic- oder Manga-Download-Ordner, dessen Zielordner fehlt | „Für die Kategorie Manga ist kein Zielordner festgelegt, deshalb kann aus dem Ordner „…“ nicht automatisch verschoben werden.“ |

* **Knöpfe:** *„Jetzt einrichten“* öffnet direkt *Einstellungen → Ablage* (Deep Link `/settings?tab=library`), *„Später“* blendet ihn
  für diese Sitzung aus, *„Nicht mehr anzeigen“* speichert das serverweit in den Einstellungen (`Library.HintDismissed`), solange sich der
  Zustand nicht ändert; wird später etwas gelöscht und der Zustand ein anderer, erscheint der Hinweis wieder.
* Der Hinweis erscheint **nicht** in der Einstellungsseite selbst und nicht mehr, sobald die Ablage vollständig eingerichtet ist
  (mindestens ein Zielordner und alle Kategorien der Comic-/Manga-Download-Ordner abgedeckt).
* Ergänzend zeigt der **Freigaben-Baum** bei fehlender Einrichtung unter der Überschrift „Freigaben“ eine kleine, einzeilige Zeile
  „Ablage nicht eingerichtet“ mit demselben Link. Das ist unaufdringlicher als das Banner und bleibt auch nach „Später“ sichtbar.
* Die Aktionen „In Bibliothek verschieben“ zeigen weiterhin den Grund im Tooltip, jetzt mit Link-Hinweis „Einstellungen › Ablage“.

## 11.3 Ablage-Art: Serienordner anlegen oder den ganzen Ordner mitnehmen

**Heute:** Das Ziel ergibt sich nur aus der Ablage-Vorlage; Unterordner entstehen dabei zufällig, wenn die Vorlage einen Ordnerteil hat.
Begleitdateien (nur Cover-Bilder und ähnliche) kann man optional mitnehmen. Ein **ganzer Ordner mit seinem gesamten Inhalt** lässt sich
nicht ablegen.

**Neu: Die Vorschau von „In Bibliothek verschieben“ fragt die Ablage-Art ab** (oben im Dialog, mit sofort aktualisierter Vorschau):

| Ablage-Art | Wirkung |
|---|---|
| **Dateien einzeln ablegen** (Vorgabe bei Auswahl von Dateien) | Jede Datei wird nach der Ablage-Vorlage einsortiert. Dazu ein Schalter **„Serienordner im Zielordner anlegen“** (Vorgabe: an). |
| **Ganzen Ordner mitnehmen** (Vorgabe bei „Serie fertig: Ordner in Bibliothek verschieben“) | Der komplette Quellordner mit **allem Inhalt** (Comics, Cover, `series.json`, Unterordner, sonstige Dateien) kommt als Ordner in die Bibliothek. |

**Serienordner anlegen (Schalter an):**
* Der Serienordner wird im Zielordner **bei Bedarf angelegt**; existiert er schon, wird **in den vorhandenen Ordner einsortiert**
  (Zusammenführen, Vergleich ohne Beachtung der Groß-/Kleinschreibung).
* Der Name kommt aus einer **Serienordner-Vorlage** (Einstellung, Standard `{series}`; Beispiele `{series} ({volume_start_year})` oder
  `{publisher}/{series}`), mit denselben Variablen wie beim Umbenennen. Ungültige Zeichen und zu lange Namen werden wie beim Umbenennen
  bereinigt bzw. gemeldet.
* **Ähnliche vorhandene Ordner werden vorgeschlagen, nie automatisch benutzt:** Gibt es im Zielordner keinen Ordner gleichen Namens, aber
  einen ähnlichen (z. B. „X-Men (1991)“ für „X-Men“, verglichen nach Normalisierung ohne Jahr, Sonderzeichen und Artikel), zeigt die
  Vorschau „Ähnlicher Ordner vorhanden: …“ mit der Wahl *neu anlegen* oder *in den vorhandenen Ordner*.
* Ist der Schalter **aus**, werden Dateien ohne eigenen Serienordner direkt im Zielordner (bzw. in dem Ordnerteil der Ablage-Vorlage)
  abgelegt.

**Ganzen Ordner mitnehmen:**
* Welcher Ordner: bei „Serie fertig: Ordner …“ der gewählte Ordner. Bei einer Auswahl von Dateien, die alle im **selben Ordner** liegen,
  wird der Ordner angeboten. Liegen sie in mehreren Ordnern, gilt es **je Ordner**. Ist nur ein Teil der Comics des Ordners ausgewählt,
  fragt die Vorschau: *„Nur die ausgewählten Dateien“* oder *„Ganzen Ordner mitnehmen (n weitere Dateien, x MB)“*.
* **Verschieben oder Kopieren:** Wahl im Dialog (*Verschieben* ist Vorgabe, *Kopieren* lässt die Quelle unverändert). Kopieren gleicht
  Größe und Prüfsumme ab.
* **Name des Ordners im Ziel:** *Unverändert übernehmen* (Vorgabe) oder *nach Serienordner-Vorlage umbenennen*.
* **Inhalt wird zusammengefasst angezeigt:** Anzahl Comics, Anzahl sonstiger Dateien nach Typ (Bilder, Textdateien, Sonstiges), Unterordner,
  Gesamtgröße. Optional lassen sich **Dateimuster ausschließen** (Einstellung, z. B. `*.nfo`, `Thumbs.db`, `*.url`); die Vorgabe schließt
  nichts aus. Die Liste ist ausklappbar, einzelne Einträge sind abwählbar.
* **Zusammenführen mit einem vorhandenen Ordner:** Existiert der Zielordner schon, wird zusammengeführt. Für jede Datei gilt die
  Konfliktbehandlung aus Plan 9 (gleiche Datei = Dublette, andere Datei = überspringen, mit Zusatz „(1)“ behalten oder vorhandene in den
  Papierkorb legen und ersetzen; Vorgabe überspringen).
* **Comics im Ordner werden geprüft wie sonst:** Bereitschaft (Pflichtfelder) und Warnungen gelten für die enthaltenen Comics. Nicht
  bereite Comics sind abwählbar; der Ordner wird dann **ohne** sie verschoben, und der Rest bleibt in der Quelle liegen. Das steht in der
  Vorschau („3 von 24 Comics nicht bereit, bleiben in …“).
* **Aufräumen:** Wurde verschoben und ist der Quellordner danach leer, wird er entfernt (Schalter wie bisher, Vorgabe an). Bleiben
  abgewählte Dateien übrig, bleibt er bestehen.
* **Rückgängig:** Verschieben geht über das Änderungsprotokoll zurück an den alten Ort. Beim Kopieren nimmt „Rückgängig“ die angelegten
  Kopien wieder heraus (in den Papierkorb, nie endgültig löschen).
* **Verschieben über Laufwerke und NAS:** wie bisher erst kopieren, prüfen, dann die Quelle entfernen; ein Fehler lässt die Quelle
  unverändert. Der Fortschritt zeigt Dateien und Datenmenge, der Job ist abbrechbar.

**Sicherheit:** Es wird nur innerhalb der konfigurierten Freigaben gelesen und geschrieben (Zielordner muss beschreibbar sein). Pfade
werden normalisiert, `..`, Gerätenamen und zu lange Pfade werden abgelehnt, Symlinks nach außerhalb der Freigaben werden **nicht
verfolgt** und in der Vorschau als „übersprungen“ gemeldet. Kann ein Ordner nicht vollständig gelesen werden (Zugriff verweigert), wird er
nicht verschoben, sondern gemeldet.

**Einstellungen (*Einstellungen → Ablage*):** Vorgabe der Ablage-Art je Einstieg (Dateien: einzeln; Ordner „Serie fertig“: ganzer Ordner),
Schalter **„Serienordner im Zielordner anlegen“**, **Serienordner-Vorlage**, Ausschlussmuster, Vorgabe Verschieben/Kopieren, Schalter
„Leere Quellordner entfernen“. Der bisherige Schalter „Begleitdateien mitnehmen“ bleibt für die Ablage *einzeln* bestehen.

## Technische Umsetzung

* `LibraryFolderSetting` erhält `Category` (`general` | `comic` | `manga`; Standard `general`, unbekannte Werte → `general`).
  `LibrarySettings` erhält `HintDismissed` (Zustandsschlüssel des ausgeblendeten Hinweises) und `RememberedGeneralChoice` je Ordner.
  Laden ist tolerant (KI-REQ-13); ältere `settings.json` ohne `Category` werden zu `general` migriert.
* `LibraryFolderMap` liefert zu einem Ordner die **wirksame Download-Kategorie** (tiefster zutreffender Download-Ordner) und zu einer
  Datei den `DownloadFolderInfo` mit Kategorie.
* `LibraryFilingService` bekommt eine Zuordnungsstufe `ResolveLibrary(file, choiceForGeneral)`: Reihenfolge Benutzerauswahl pro Datei →
  Kategorie des Download-Ordners (comic/manga) → Wahl für Allgemein (Comic/Manga/Nach Feld) → sonst „nicht entschieden“. Die Vorschau
  zeigt „nicht entschieden“ als Pflichtauswahl, solche Dateien werden nicht verschoben.
* `LibraryFilingOptions` erhält `Mode` (`Files` | `WholeFolder`), `CreateSeriesFolder`, `SeriesFolderTemplate`, `FolderTransfer` (`Move` | `Copy`),
  `RenameFolderByTemplate`, `ExcludePatterns`. `LibraryFilingService.PreviewAsync` bildet für `WholeFolder` einen **Ordnerplan**
  (Comics mit Bereitschaft, Begleitdateien, Unterordner, ausgeschlossene und übersprungene Einträge, Größen); die Ausführung nutzt die
  vorhandene Logik für verifiziertes Kopieren, Verschieben, Konflikte, Papierkorb und Änderungsprotokoll. Ähnliche Ordner im Ziel
  werden über die vorhandene Normalisierung (`UnicodeText.NormFold`, ohne Jahr und Artikel) gesucht, nur als Vorschlag.
* Neue Dialoge: *„In welche Bibliothek?“* (nur wenn Allgemein-Dateien dabei sind) und die Pflichtauswahl im Auto-Tag-Dialog.
* `SetupHintService` (Web, Scoped) berechnet aus Freigaben und `LibrarySettings` den aktuellen Hinweis mit Zustandsschlüssel; Banner-
  Komponente `LibrarySetupBanner` im Explorer und in der Projektansicht, Zeile im Baum, Deep Link auf den Tab „Ablage“.
* Tests: Kategorien-Migration, wirksame Kategorie bei verschachtelten Download-Ordnern, Auflösung der Bibliothek (alle Kombinationen
  inkl. gemischter Auswahl und Abweichung Feld/Ordner), Dialog nur bei Allgemein, Auto-Tag-Pflichtauswahl, Hinweiszustände und ihr
  Ausblenden/Wiedererscheinen, Link zum Tab.

## Pakete

| Paket | Inhalt | benötigt |
|---|---|---|
| K1 | Kategorie je Download-Ordner (Modell, Migration, Prüfung, Tab „Ablage“), **Rollensymbole statt Ordnersymbol** (Baum, Liste, Breadcrumb, Ordner-Dialog, Tooltips, `aria-label`; ersetzt die Symbole hinter dem Namen aus Plan 9), Einrichtungshinweis (Banner im Explorer und in der Projektansicht, Zeile im Baum, „Nicht mehr anzeigen“) | – |
| K2 | Zuordnung der Bibliothek beim Verschieben (Kategorie des Ordners, Rückfrage bei Allgemein, gemischte Auswahl, Warnung bei Abweichung zum Feld „Manga“), Pflichtauswahl im Auto-Tag-Dialog, Auto-Verschieben aus Comic/Manga-Ordnern | K1 |
| K3 | Ablage-Art im Verschieben-Dialog: Serienordner anlegen (Vorlage, ähnliche Ordner vorschlagen), ganzen Ordner mitnehmen (Verschieben/Kopieren, Inhaltsübersicht, Ausschlussmuster, Zusammenführen, Rückgängig), Einstellungen | K2 |
| R10 | Review und Browsertest (Comic-/Manga-/Allgemein-Ordner, gemischte Auswahl, Hinweiszustände, Auto-Tag mit Verschieben, Serienordner, ganzer Ordner, NAS-Pfade) | K1, K2, K3 |

Vier Runden mit je einem Agenten; K1, K2 und K3 bauen aufeinander auf, R10 prüft alles.

## Annahmen, die du ändern kannst

1. Bestehende Download-Ordner werden zu **Allgemein** (vorsichtig, es wird gefragt).
2. Bei Allgemein erscheint die Frage **immer**; „merken“ wählt nur vor.
3. Ordner in verschachtelten Download-Ordnern: der **tiefer liegende** gilt.
4. Abweichung Feld/Ordner wird **gewarnt, nicht blockiert**.
5. Der Einrichtungshinweis lässt sich dauerhaft ausblenden, kommt aber zurück, wenn sich der Zustand ändert.
6. Bei Dateiauswahl ist die Vorgabe „einzeln ablegen mit Serienordner“, bei „Serie fertig: Ordner“ ist es „ganzen Ordner mitnehmen“ (Verschieben).
7. Ähnliche Ordner im Ziel werden nur vorgeschlagen, nie ungefragt zusammengeführt.
8. Beim Mitnehmen eines ganzen Ordners werden **keine** Dateitypen ausgeschlossen, solange du keine Ausschlussmuster einträgst.
