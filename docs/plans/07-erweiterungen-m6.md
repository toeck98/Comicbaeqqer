# Plan 7 – Erweiterungen (Meilenstein M6)

Diese Funktionen kommen **nach** dem Gesamt-Review R5 des Grundumfangs (Pläne 01–06). Sie bauen auf dem
Metadaten-Index, den Projekten, der Massenbearbeitung und dem Rückgängig-Journal auf. Reihenfolge und
Abhängigkeiten stehen am Ende.

Gemeinsame Regeln wie überall: jede Dateioperation über `IFileAccessPolicy`, atomar und verifiziert
schreiben, Fehler pro Datei isolieren, Ergebnis pro Datei als `OperationStatus`, Nur-Lesen-Freigaben
respektieren, CBR nur nach Konvertierungsfrage beschreiben, Oberfläche deutsch.

---

## 7.1 Änderungsprotokoll mit Wiederherstellung (zentrale Grundlage)

**Ziel:** Jede Änderung an einer Datei wird protokolliert und lässt sich zurücknehmen, und zwar als
ganze Version **oder Wert für Wert**.

**Was protokolliert wird** (jeder Schreibvorgang, egal woher): Tags speichern, Massenbearbeitung,
Auto-Tag, Dateiname-Parsen, CBL-Transformation, Tags löschen/kopieren, Umbenennen/Verschieben,
Konvertieren, Cover austauschen, Bilder entfernen (7.8, 7.9).

**Eintrag pro Änderung und Datei:** Zeitpunkt, Benutzer (mit Anmeldung, sonst leer), auslösende
Aktion samt Job-ID, Pfad vorher/nachher (Freigabe + relativer Pfad), Zustand der Metadaten vorher
und nachher (als Feldliste, damit Unterschiede feldweise berechnet werden) und die **originale
`ComicInfo.xml` byte-genau**. Bei Eingriffen in den Archivinhalt (Bilder entfernen, Cover
tauschen, Konvertieren) zusätzlich die betroffenen Bilder bzw. das Original im **Papierkorb**.

**Ansichten:**
* **Pro Datei** (Reiter „Verlauf“ im Editor): Liste der Änderungen, neueste oben. Jede Zeile zeigt
  „Feld: alt → neu“ in Kurzform; Detailansicht mit allen Feldern.
* **Global** (Seite „Änderungsprotokoll“): Filter nach Zeitraum, Benutzer, Aktion, Freigabe/Ordner,
  Projekt, Job; gruppiert nach Job. Ein Job lässt sich als Ganzes zurücknehmen (ersetzt die
  Rückgängig-Funktion der Massenbearbeitung, Plan 04, die darauf aufsetzt).

**Wiederherstellen:**
* **Ganze Version:** „Auf Stand vom 14.10. 18:02 zurücksetzen“.
* **Einzelne Werte:** In der Detailansicht Häkchen pro Feld; „Ausgewählte Felder wiederherstellen“
  setzt nur diese Felder auf den damaligen Wert, alles andere bleibt, wie es jetzt ist. Das geht
  auch für mehrere Dateien gleichzeitig (Feld „Verlag“ in allen Dateien eines Jobs zurücksetzen).
* **Vorschau vor dem Anwenden** (alt → neu), Konflikthinweis, wenn das Feld seitdem erneut geändert
  wurde („Feld wurde danach noch zweimal geändert, aktueller Wert: …“). Der Benutzer entscheidet.
* Die Wiederherstellung ist selbst eine protokollierte Änderung und damit wieder rücknehmbar.
* Dateien, die inzwischen verschoben oder umbenannt wurden, werden über die Pfadhistorie gefunden.
  Gelöschte oder nicht mehr auffindbare Dateien zeigen „Datei nicht mehr vorhanden“.
* Papierkorb-Inhalte (entfernte Bilder, Original vor Konvertierung) lassen sich ebenfalls
  zurückholen, solange sie nicht abgelaufen sind.

**Speicherung und Begrenzung nach Speicherplatz:** Tabelle `change_log` (und `change_log_fields`) in
`comicbaeqqer.db`, größere Blobs (ComicInfo-Originale, Bilder, Dateien im Papierkorb) als Dateien unter
`<DataDirectory>/history/`. Die Begrenzung erfolgt **nach Speicherplatz, nicht nach Zeit**:
* **Frei einstellbar in der Software** (Einstellungen → Untermenü **„Speicher & Verlauf“**): maximale
  Größe des Änderungsprotokolls (Standard 5 GB) und maximale Größe des Papierkorbs (Standard 10 GB).
  Änderungen gelten sofort; wird das Limit verkleinert, werden die ältesten Einträge beim nächsten
  Aufräumen entfernt (mit Rückfrage, wie viel gelöscht würde).
* **Anzeige des Verbrauchs** im selben Untermenü, aber auch als kleine Anzeige in der Fußzeile:
  Balken „3,2 von 5 GB belegt“ je für Protokoll und Papierkorb, Anzahl Einträge, ältester Eintrag,
  Aufschlüsselung nach Aktion (Tags, Bilder, Originale vor Konvertierung). Ergänzend zeigt die
  Übersicht den Verbrauch der anderen Zwischenspeicher (Vorschaubilder, Entpack-Cache, Online-Cache,
  Index-Datenbank), jeweils mit Schaltfläche „Leeren“. Hinweis bei 90 % („Älteste Einträge werden bald
  gelöscht“).
* **Verhalten bei vollem Speicher:** Die **ältesten Einträge werden zuerst gelöscht** (Papierkorb
  und Protokoll getrennt), nie der Eintrag, der gerade geschrieben wird. Passt ein einzelner Job allein
  nicht in das Limit, wird vorher gewarnt („Dieser Job braucht ca. X GB, das Limit ist Y GB“) und der
  Benutzer entscheidet: Limit erhöhen, ohne Papierkorb für Bilder fortfahren oder abbrechen.
* Optional (Schalter, Standard aus): zusätzlich Einträge löschen, die älter als N Tage sind.
* Aufräumen läuft im `MaintenanceService` und nach jedem größeren Job. Ein Eintrag wird **vor** dem
  Schreiben angelegt (bei Fehler als „nicht ausgeführt“ markiert).

---

## 7.2 Zusätzliche Seitenoperationen im Archiv (technische Grundlage für 7.8 und 7.9)

Neue, atomare, verifizierte Operationen auf beschreibbaren Archiven (CBZ, CB7, Ordner): Seite
**entfernen**, **hinzufügen** (an einer Position), **ersetzen**, **verschieben**. Jede Operation
aktualisiert die `<Pages>`-Liste der `ComicInfo.xml` konsistent (Index-Verschiebung, Seitenzahl,
Cover-Typ, Doppelseiten), hält die natürliche Sortierung der Dateinamen ein und schreibt das
Protokoll (7.1). Ungültige Ergebnisse werden abgelehnt: Archiv ohne Seite, Titelseite entfernt,
Seitenzahl unter einstellbarem Minimum (Standard 3). Schreibschutz und Konvertierungsfrage wie bei
Tags. Erweiterung der Archiv-Schnittstelle über `contract-changes`.

---

## 7.3 Lücken-Report je Serie

**Frage:** Welche Hefte fehlen mir in einer Serie?

* **Eingabe:** eine Serie bzw. ein Volume (aus dem Index über die gespeicherte Comic-Vine-Volume-ID,
  oder per ID/URL von Hand), Auswahl eines Ordners/Projekts oder „alle Serien meines Bestands“.
* **Berechnung:** Heftliste des Volumes von Comic Vine (aus dem Cache, mit „frisch laden“) gegen die
  Hefte im Bestand (Index, Nummern normalisiert über `IssueString`, `1` = `001` = `1.0`).
* **Ausgabe:** Tabelle je Serie: Anzahl bekannt/vorhanden/fehlend, Liste der fehlenden Nummern mit
  Titel und Erscheinungsdatum, farbig (komplett / lückenhaft). Ausnahmen: Hefte als „bewusst
  nicht gesammelt“ markieren (Varianten, Annuals), Serie als „abgeschlossen“ markieren; beides wird
  gespeichert und beim nächsten Mal berücksichtigt.
* **Aktionen:** Fehlliste als CSV/Text exportieren; als **Projekt mit Platzhaltern** anlegen (die
  Platzhalter aus Plan 03), sodass sie beim späteren Hinzufügen zugeordnet werden können.
* **Technik:** Neuer Dienst `IGapReportService` (Tagging) auf `IMetadataIndex` und
  `IMetadataSource.FetchIssuesInSeriesAsync`; Tabelle `gap_ignores`. Dateien ohne Volume-ID im
  Tag erscheinen in einer Liste „nicht zuordenbar“ mit dem Angebot, per Auto-Tag eine ID zu setzen.

---

## 7.4 Qualitäts-Dashboard

**Frage:** Wie sauber ist mein Bestand, und wo muss ich nachbessern?

* **Kennzahlen** für Freigabe, Ordner (rekursiv), Projekt oder Auswahl: Anzahl Dateien, davon ohne
  ComicInfo, ohne Serie/Nummer/Jahr/Verlag, ohne Comic-Vine-ID, Endung passt nicht zum Inhalt, nicht
  lesbar/beschädigt, passwortgeschützt, nur lesbar (CBR), Seitenzahl auffällig, kein Titelseiten-Typ,
  Sprache fehlt. Jede Prüfung ist einzeln ein-/ausschaltbar; eigene Prüfungen entstehen über die
  Filter aus 7.5.
* **Darstellung:** Kacheln mit Zahl und Balken (Anteil am Bestand); Klick auf eine Kachel öffnet die
  betroffenen Dateien in der Liste. Ein Zeitverlauf (wie viele Probleme gab es letzte Woche) ist eine
  spätere Idee und nicht Teil des Pakets.
* **Aktionen:** „Problemdateien als Projekt anlegen“, danach Auto-Tag/Massenbearbeitung wie gewohnt.
* **Technik:** Reine Abfragen auf dem Metadaten-Index; Prüfungen als Filterbausteine von 7.5
  umgesetzt, deshalb wird 7.5 zuerst gebaut. Die Indizierung läuft im Hintergrund weiter; das
  Dashboard zeigt „X von Y Dateien indiziert“, damit die Zahlen nicht vorgetäuscht vollständig wirken.

---

## 7.5 Intelligente Projekte (frei einstellbare Filter)

Ein **intelligentes Projekt** ist ein Projekt, dessen Dateien sich aus einer Filterdefinition ergeben
und sich automatisch aktualisieren, wenn sich der Index ändert.

* **Filter-Editor:** Bedingungen frei kombinierbar (UND/ODER, verschachtelte Gruppen, Negation).
  Felder: Serie, Nummer, Titel, Jahr/Monat, Verlag, Imprint, Genre, Tags, Charaktere, Teams, Orte,
  Story-Arc, Mitwirkende (Person und/oder Rolle), Sprache, Altersfreigabe, Format, Seitenzahl,
  Dateigröße, Dateiformat (CBZ/CBR/…), Endung, hat ComicInfo, hat Comic-Vine-ID, Freigabe, Ordner/Pfad,
  geändert/hinzugefügt am, Status der letzten Aktion, Lesefehler, Nur-Lesen.
  Operatoren je nach Feldtyp: ist/ist nicht, enthält, beginnt/endet mit, regulärer Ausdruck,
  in Liste, größer/kleiner/zwischen, leer/nicht leer, vor/nach/in den letzten N Tagen.
* **Bereich:** alle Freigaben oder bestimmte Freigaben/Ordner (mit/ohne Unterordner).
* **Sortierung** frei wählbar (inkl. natürlicher Nummernsortierung), optional Gruppierung.
* **Verhalten:** Wie ein normales Projekt bedienbar (Liste, Editor, Massenbearbeitung, Batch-Aktionen).
  Es gibt kein manuelles Hinzufügen/Entfernen; dafür „**In normales Projekt umwandeln**“
  (friert die aktuelle Trefferliste ein). Die Anzahl der Treffer steht im Projektbereich.
* **Vorlagen:** Die Qualitätsprüfungen aus 7.4 stehen als vorgefertigte Filter zur Auswahl.
* **Technik:** `FilterExpression` (Core, serialisierbar als JSON, reiner Evaluator über Indexfelder,
  Übersetzung nach SQL für große Bestände); `projects` erhält `kind` (`manual` | `smart`) und
  `filter_json` (Migration Version 2, von tagging-data). Regulärer Ausdruck mit Timeout gegen
  Endlosschleifen; ungültige Filter werden mit Fehlermeldung abgelehnt.

---

## 7.6 Umbenennen direkt beim Taggen

* Schalter **„Nach dem Speichern umbenennen“** (Vorlage aus den Einstellungen oder eine eigene) bei:
  Speichern im Editor, Auto-Tag, Massenbearbeitung.
* **Gemeinsame Vorschau:** je Datei die Tag-Änderungen („alt → neu“) **und** der neue Dateiname
  (auch Zielordner, wenn Verschieben aktiv ist), mit Warnungen (Name zu lang, Kollision, ungültig,
  Datei in Nur-Lesen-Freigabe).
* **Ablauf pro Datei:** erst Tags schreiben und verifizieren, dann umbenennen; scheitert das
  Umbenennen, bleibt der Tag-Schritt erhalten, und das Ergebnis meldet beides getrennt. Projekte, Index
  und Protokoll folgen über das `FileMoved`-Ereignis. Beides erscheint als **ein** Eintrag im
  Änderungsprotokoll und lässt sich gemeinsam zurücknehmen.

---

## 7.7 Tastatur-Schnellbearbeitung

* **Liste:** ↑/↓ Datei wählen, Enter öffnet im Editor, Leertaste markiert, Strg+A alle.
* **Editor:** Strg+S speichern, **Strg+Enter speichern und nächste Datei**, Alt+↓/Alt+↑ nächste/vorige
  Datei (mit Rückfrage bei ungespeicherten Änderungen), Esc verwirft das Feld.
* **Feldsprung:** **Strg+K** öffnet eine Schnellsuche („Verlag“, „Genre“, …), Enter springt ins Feld;
  Tab/Shift+Tab in sinnvoller Reihenfolge.
* **Hilfe:** `?` zeigt alle Kürzel. Kürzel stehen auch in den Tooltips.
* Kürzel kollidieren nicht mit Browserfunktionen und sind in Eingabefeldern nur aktiv, wenn sie dort
  nichts anderes bedeuten. Konfigurierbar sind sie in der ersten Version nicht.

---

## 7.8 Cover-Vergleich nebeneinander

(ComicTagger zeigte Kandidaten-Cover bereits; hier wird es ausgebaut.)

* In **Auto-Tag-Prüfung**, **Trefferauswahl** und **Online-Suche** erscheinen Cover der Datei und das
  Online-Cover (inklusive aller alternativen Cover) **nebeneinander**, groß und mit Zoom.
* Pro Paar der **Übereinstimmungswert** (aus den Hashes: aHash/dHash/pHash-Abstand, in Prozent
  und als Ampel), klar beschriftet, welches Cover-Paar den besten Wert erreicht.
* **Überlagerung** (Schieberegler zwischen beiden Bildern) und Differenzansicht als Hilfe bei
  ähnlichen Covern (Varianten).
* Auswahl des passenden **alternativen Covers** durch Klick; die Entscheidung wird gespeichert und
  fließt in die Bewertung ein.
* Tastatur: ←/→ Kandidat wechseln, Enter übernehmen, S überspringen.

---

## 7.9 Cover austauschen oder zusätzlich hinzufügen

* **Quellen für das neue Cover:** Cover von Comic Vine (aus der Treffer-/Online-Ansicht, inklusive
  alternativer Cover), eine **hochgeladene Bilddatei** (Größe und Typ begrenzt, Bild muss
  dekodierbar sein), oder **eine andere Seite des Archivs** (Seite wird zur Titelseite).
* **Aktion:**
  * **Ersetzen:** neues Bild wird Seite 1, das alte Cover wird entfernt oder (Auswahl) als
    „InnerCover/Sonstige“ behalten.
  * **Zusätzlich hinzufügen:** neues Bild wird Titelseite, das bisherige Cover rückt nach hinten und
    behält seinen Seitentyp (z. B. „Story“ bzw. „InnerCover“).
* **Vorschau** vor dem Schreiben (alt/neu nebeneinander); Bild bleibt unverändert (Originalbytes)
  oder wird auf eine einstellbare Maximalgröße verkleinert/neu kodiert (Standard: unverändert).
* **Mehrere Dateien:** „Cover von Comic Vine einsetzen“ als Option im Auto-Tag und als Aktion für
  die Auswahl (nur mit Einzelbestätigung oder nach Vorschau der Liste).
* Läuft über die Seitenoperationen (7.2), wird protokolliert (7.1) und lässt sich mit dem
  **Original-Cover aus dem Papierkorb** wiederherstellen. Nur in beschreibbaren Formaten; CBR nach
  Konvertierungsfrage.

---

## 7.10 Intelligente Bildbereinigung (fremde Bilder im Comic)

**Ziel:** Bilder, die nicht zum Comic gehören (Werbeseiten, Scan-Gruppen-Zettel, Fremdwerbung,
„Ripped by …“-Seiten), werden erkannt, nach Bewertung durch dich für immer automatisch behandelt.

**Erkennung neuer Kandidaten** (läuft als asynchroner Hintergrundjob über Ordner/Projekt/Auswahl,
nutzt die Bild-Hashes der Identifikation):
1. **Häufigkeit:** Ein Bild (oder ein fast identisches nach Hash-Abstand), das in vielen
   verschiedenen Archiven auftaucht, besonders an derselben Position (letzte/erste Seite), ist der
   stärkste Hinweis. Mindesthäufigkeit einstellbar (Standard: mindestens 3 Archive).
2. **Auffälligkeiten:** ungewöhnliche Bildgröße/Seitenverhältnis, sehr kleine Datei, Seitentyp
   „Advertisement“ in der ComicInfo, typische Dateinamen (zzz…, credits, scan, ad).
3. Bereits bewertete Bilder (Black-/Whitelist) werden nicht erneut vorgelegt.

**Bewertung (Warteschlange „Bildprüfung“)** – keine Unterbrechung des Arbeitens, jederzeit später
abzuarbeiten:
* Eine Seite mit Liste der **neuen Kandidaten**: Vorschaubild, in wie vielen Dateien gefunden, an
  welchen Positionen, Beispieldateien (Klick öffnet die Seite im Archiv).
* Entscheidung je Kandidat: **„Gehört nicht zum Comic“** (→ Blacklist), **„Gehört zum Comic“**
  (→ Whitelist), **„Später“**. Mehrfachauswahl und Tastatur (X = nicht gehörig, J = gehört,
  Leertaste = später).
* Zähler im Menü „n offene Bildprüfungen“.

**Listen:**
* Blacklist und Whitelist speichern pro Eintrag: Hashes (exakter Bytehash + Wahrnehmungshashes),
  Abstandsschwelle (Standard eng, einstellbar), Vorschaubild, Herkunft/Datum, Bemerkung.
* **Verwaltungsseite:** Einträge ansehen, Schwelle ändern, Eintrag löschen oder von Black- auf Whitelist
  verschieben, Import/Export als Datei, damit sich Listen zwischen Installationen teilen lassen.

**Automatische Behandlung:**
* **Whitelist-Bilder** werden bei jeder Prüfung ignoriert.
* **Blacklist-Bilder:** Schalter „Automatisch entfernen“ (Standard **an**) für Bereinigungsjobs und
  optional beim Auto-Tag. Bei „aus“ werden Treffer nur markiert und in einer Liste zur Freigabe
  angeboten.
* **Sicherungen** (jeweils prüfbar vor dem Anwenden, „Trockenlauf“ mit Vorschau):
  * nie entfernen, wenn die Titelseite betroffen wäre oder weniger als das einstellbare Minimum an
    Seiten übrig bliebe (Standard 3), solche Dateien landen in der Prüfliste;
  * Seitenliste der `ComicInfo.xml` wird konsistent mitgeführt (7.2);
  * entfernte Bilder wandern in den **Papierkorb** (7.1) und sind wiederherstellbar;
  * nur beschreibbare Formate; CBR wird nur nach Konvertierungsfrage verändert;
  * konservative Hash-Schwellen und Kombination mehrerer Hashes gegen Fehlalarme.

**Technik:** `IPageFingerprintStore` (Hashes aller Seiten pro Archiv-Version im Index, damit nicht
bei jedem Lauf alles neu berechnet wird, Tabelle `page_fingerprints`), `IImageListStore` (Tabellen
`image_blacklist`, `image_whitelist`, `image_review_queue`), `ImageCleanupService` (Erkennung,
Anwendung als Batch-Job mit Fortschritt, Abbruch und Ergebnis je Datei). Rechenintensiv, deshalb
gedrosselt (Parallelität einstellbar) und nur auf ausdrücklichen Start oder nach Indexlauf.

---

## 7.11 Dubletten-Finder

**Frage:** Welche Hefte habe ich doppelt, und welche Fassung soll bleiben?

**Erkennungsstufen** (einzeln ein-/ausschaltbar, Bereich: Ordner, Projekt, Auswahl oder alle Freigaben):
1. **Identische Dateien:** gleicher Dateihash (byte-gleich).
2. **Gleicher Inhalt in anderem Behälter:** alle Seiten haben gleiche Hashes in gleicher Reihenfolge
   (z. B. CBR und CBZ desselben Scans, andere Kompression oder andere Dateinamen).
3. **Gleiches Heft:** gleiche Comic-Vine-ID oder gleiche Kombination aus Serie, Nummer und Jahr
   (Normalisierung wie beim Lücken-Report), auch bei unterschiedlichen Scans.
4. **Gleiches Cover:** Cover-Hash-Abstand unter einer einstellbaren Schwelle (findet Dubletten ohne
   brauchbare Tags). Diese Stufe ist langsamer und wird nur auf Wunsch ausgeführt.
Treffer werden zu **Gruppen** zusammengefasst, mit Angabe der Stufe und einer Sicherheit.

**Anzeige:** Seite „Dubletten“ mit der Gruppenliste; jede Gruppe zeigt die Dateien **nebeneinander**:
Cover, Pfad (Freigabe/Ordner), Format, Dateigröße, Seitenzahl, Auflösung der Seiten, Qualität der
Tags (Vollständigkeit in Prozent, Comic-Vine-ID vorhanden), Änderungsdatum, Schreibschutz. Verschiedene
Werte sind hervorgehoben. Ein Klick öffnet die Datei im Editor, ein weiterer den Cover-Vergleich (7.8).

**Empfehlung:** Je Gruppe wird eine Datei als „Behalten“ vorgeschlagen (mehr Seiten, höhere Auflösung,
vollständigere Tags, beschreibbares Format wie CBZ, größerer Umfang), mit einer kurzen Begründung.
Die Gewichtung der Kriterien ist einstellbar. Der Benutzer entscheidet immer selbst.

**Aktionen je Gruppe oder für eine Auswahl von Gruppen:**
* **Behalten und andere entfernen:** Die übrigen Dateien werden **nicht endgültig gelöscht, sondern in den
  Papierkorb verschoben** (7.1; zählt gegen sein Speicherlimit und lässt sich wiederherstellen).
  Immer mit Bestätigung und Liste, was passiert; nur in beschreibbaren Freigaben.
* **Tags übernehmen:** vor dem Entfernen fehlende Werte der entfernten Dateien in die behaltene
  Datei übernehmen (Vorschau, feldweise wählbar).
* **Kein Duplikat:** Die Gruppe (genauer: das Dateipaar) wird als „bewusst verschieden“ gespeichert und
  nicht mehr angezeigt (Varianten, Neuauflagen). Die Liste lässt sich verwalten.
* **Als Projekt anlegen** für spätere Bearbeitung; **Liste exportieren** als CSV.
* Alle Aktionen laufen als Job mit Ergebnis je Datei und stehen im Änderungsprotokoll.

**Technik:** `IDuplicateFinder` (Tagging) auf `IMetadataIndex`, `IPageFingerprintStore` (Fingerabdrücke
aus 7.10, deshalb nach E5) und `ImageHasher`; Gruppierung über Hash-Buckets bzw. einen BK-Baum für den
Hamming-Abstand, damit auch große Bestände schnell bleiben; Tabelle `duplicate_ignores`. Die Suche
läuft als abbrechbarer Hintergrundjob mit Fortschritt und stellt Ergebnisse schrittweise dar.

---

## Reihenfolge, Pakete und Abhängigkeiten

| Paket | Inhalt | benötigt |
|---|---|---|
| E1 | Änderungsprotokoll: Speicher, Protokollierung aller Schreibwege, Papierkorb, Aufräumen (7.1 Kern) | R5 |
| E2 | Verlauf-/Protokoll-Oberfläche und Wiederherstellen ganz/feldweise, Job-Rückgängig darauf (7.1 UI) | E1 |
| E3 | Seitenoperationen im Archiv (7.2) | E1 |
| E4 | Cover austauschen/hinzufügen inkl. UI (7.9) | E3 |
| E5 | Bildbereinigung Kern: Fingerabdrücke, Listen, Erkennung, Bereinigungsjob (7.10) | E3 |
| E6 | Bildprüfung-Oberfläche, Listenverwaltung, Trockenlauf (7.10) | E5 |
| E7 | Intelligente Projekte: Filtermodell, Editor, Auswertung (7.5) | R5 |
| E8 | Qualitäts-Dashboard (7.4) | E7 |
| E9 | Lücken-Report (7.3) | R5 |
| E10 | Umbenennen beim Taggen (7.6) | E1 |
| E11 | Tastatur-Schnellbearbeitung (7.7) | R5 |
| E12 | Cover-Vergleich nebeneinander (7.8) | R5 |
| E13 | Dubletten-Finder (7.11) | E1, E5, E12 |
| E14 | Einstellungen „Speicher & Verlauf“ mit Verbrauchsanzeige und Fußzeilen-Anzeige (7.1) | E1 |
| R6 | Review M6 inkl. Browsertest | alle |

Wellen (je zwei Pakete parallel): E1+E7, E2+E3, E4+E5, E6+E8, E9+E10, E11+E12, E13+E14, R6.

## Annahmen, die du jederzeit ändern kannst

1. Blacklist-Treffer werden **standardmäßig automatisch entfernt**, aber nur mit den genannten
   Sicherungen und mit Wiederherstellung aus dem Papierkorb.
2. Änderungsprotokoll und Papierkorb werden **nach Speicherplatz** begrenzt (Standard 5 GB und 10 GB,
   in der Software einstellbar, mit Verbrauchsanzeige). Die zeitliche Begrenzung ist nur ein optionaler
   Zusatzschalter (Standard aus).
3. Mindestseitenzahl nach dem Entfernen von Bildern: 3.
4. Die Tastaturkürzel sind in Version 1 fest.
5. Der Dubletten-Finder ist enthalten (7.11). Entfernte Dubletten gehen immer in den Papierkorb,
   nie direkt in die endgültige Löschung.
