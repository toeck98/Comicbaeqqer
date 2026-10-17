# Plan 8 – Bedienung und Layout

## Ausgangslage (Stand 17.10.2026)

* Die Werkzeugleiste über der Dateiliste zeigt **15 gleichrangige Knöpfe** in einer Reihe (Speichern, Online
  suchen, Wörtliche Suche, Automatisch identifizieren, Auto-Tag, Umbenennen, Cover austauschen, Cover von Comic
  Vine einsetzen, Als CBZ exportieren/konvertieren, Tags löschen, Tags kopieren, Dateiname parsen,
  CBL-Transformation, Zu Projekt hinzufügen, Pfad kopieren). Weitere Funktionen (Bildbereinigung, Dubletten,
  Qualität, Lücken) sind nur über eigene Seiten erreichbar.
* Es gibt **kein Kontextmenü**. Ein Rechtsklick zeigt das Browsermenü.
* Die Seitenvorschau skaliert mit der Spaltenbreite, ihre Höhe ist nicht einstellbar.
* Die drei Spalten (Freigaben/Projekte – Dateiliste – Vorschau/Editor) haben **feste Breiten** und lassen sich nicht
  einklappen. Am Layout wird nichts gespeichert, abgesehen von der Spaltenauswahl der Dateiliste.

## 8.1 Aktionen übersichtlich darstellen

**Eine Quelle für alle Aktionen (Aktionskatalog).** Jede Funktion wird einmal beschrieben und von allen Stellen
benutzt: Werkzeugleiste, Kontextmenü (8.2), Befehlspalette (Strg+K, siehe unten) und Tastaturhilfe (`?`). Pro Aktion:

| Eigenschaft | Beispiel |
|---|---|
| Name und Symbol | „Auto-Tag“, Zauberstab |
| Gruppe | Online |
| Tastenkürzel (falls vorhanden) | – |
| Gilt für | eine Datei / mehrere Dateien / Ordner / Projekt |
| Verfügbar, wenn … | Auswahl nicht leer, Format beschreibbar oder konvertierbar, Freigabe nicht nur lesbar, Comic-Vine-Schlüssel gesetzt, 7-Zip vorhanden |
| Begründung, wenn nicht verfügbar | „Nur-Lesen-Freigabe“, „Kein Comic-Vine-Schlüssel eingerichtet“ |
| Gefährlich (Rückfrage) | Tags löschen, Dubletten entfernen, Bilder entfernen |

**Gruppen** (in dieser Reihenfolge):

| Gruppe | Aktionen |
|---|---|
| Datei | Speichern, Umbenennen, Als CBZ exportieren/konvertieren, Pfad kopieren, Im Explorer zeigen |
| Online | Online suchen, Wörtliche Suche, Automatisch identifizieren, Auto-Tag, Cover von Comic Vine einsetzen |
| Tags | Dateiname parsen, CBL-Transformation, Tags kopieren, Tags löschen, Verlauf anzeigen |
| Seiten und Cover | Cover austauschen, Seiten bearbeiten, Bilder bereinigen (Auswahl) |
| Projekt | Zu Projekt hinzufügen, Aus Projekt entfernen (nur im Projekt) |
| Prüfen | Dubletten suchen, Qualität prüfen, Lücken-Report (jeweils für die Auswahl bzw. den Ordner) |

**Neue Werkzeugleiste:**
* Links die drei häufigsten Aktionen als **Knöpfe mit Symbol und Text**: Speichern, Auto-Tag, Online suchen.
* Danach je Gruppe **ein Knopf mit Aufklappmenü** (Symbol + Gruppenname, z. B. „Tags ▾“). Das Menü zeigt
  Symbol, Name und Kürzel jeder Aktion.
* Rechts die **Auswahlanzeige** („3 Dateien ausgewählt“) und ein Menü „⋯ Mehr“, in das bei schmalem Fenster
  automatisch die Gruppen wandern, die nicht mehr passen.
* **Nicht verfügbare Aktionen** bleiben sichtbar, sind ausgegraut und zeigen die Begründung als Tooltip, damit
  man versteht, warum etwas gerade nicht geht.
* Welche Aktionen als Direktknöpfe erscheinen, ist in einer späteren Ausbaustufe einstellbar. In Version 1 sind es fest
  die drei oben genannten.

**Befehlspalette:** Strg+K sucht bisher nur Felder des Editors. Sie bekommt zusätzlich alle Aktionen des
Katalogs („Auto-Tag“ tippen, Enter), mit denselben Verfügbarkeitsregeln.

## 8.2 Kontextmenü

* **Rechtsklick auf eine Datei** (Liste und Kacheln). Ist die Datei nicht ausgewählt, wird sie zuerst allein
  ausgewählt, wie im Windows-Explorer. Ist sie Teil der Auswahl, gilt das Menü für die ganze Auswahl. Die
  Kopfzeile des Menüs nennt den Bezug: „X-Men 001.cbz“ oder „5 Dateien“.
* **Inhalt:** die Aktionen des Katalogs, gegliedert nach den Gruppen aus 8.1, mit Symbol, Kürzel und Untermenüs
  je Gruppe. Oben steht „Öffnen im Editor“ fett. Nicht verfügbare Einträge sind ausgegraut und zeigen ihre
  Begründung. Gefährliche Aktionen stehen unten, sind rot markiert und fragen vor dem Ausführen nach.
* **Rechtsklick auf einen Ordner** (im Baum und in der Liste): Öffnen, „Mit Unterordnern anzeigen“, Ordner zu
  Projekt hinzufügen (mit/ohne Unterordner), Auto-Tag für den Ordner, Bildbereinigung, Dubletten,
  Qualitäts-Dashboard und Lücken-Report für diesen Ordner, Volume-ID für den Ordner merken, Pfad kopieren.
* **Rechtsklick auf ein Projekt** (Projektbereich): Öffnen, Umbenennen, Duplizieren, In normales Projekt umwandeln
  (bei intelligenten Projekten), CSV exportieren, Löschen.
* **In der Projektansicht** kommen zusätzlich „Aus Projekt entfernen“ und „Im Explorer zeigen“ hinzu.
* **Bedienung ohne Maus:** Menütaste bzw. Umschalt+F10 öffnet das Menü für die markierte Zeile, Pfeiltasten
  navigieren, Enter führt aus, Esc schließt. Auf Touch-Geräten öffnet ein langer Druck das Menü.
* **Auffindbarkeit:** Jede Zeile hat beim Überfahren zusätzlich einen kleinen „⋮“-Knopf, der dasselbe Menü öffnet.
* Das Browser-Kontextmenü wird nur innerhalb der Dateiliste, des Baums und des Projektbereichs ersetzt. In
  Eingabefeldern bleibt es erhalten (Kopieren/Einfügen).

## 8.3 Seitenvorschau mit fester Höhe

* Die Vorschau (Cover/Seite) bekommt eine **einstellbare feste Höhe** in Pixeln. Das Bild wird in diese Höhe
  eingepasst, das Seitenverhältnis bleibt erhalten, die Breite ergibt sich daraus. Bei Doppelseiten wird zusätzlich
  auf die Spaltenbreite begrenzt.
* **Einstellung direkt an der Vorschau:** kleiner Schieberegler bzw. Eingabefeld (z. B. 150–900 px, Standard 400 px),
  dazu „An Spalte anpassen“ als bisheriges Verhalten. Tasten `+`/`-` bei fokussierter Vorschau.
* Der Bereich darunter (Editor) beginnt immer an derselben Stelle. Die Ansicht springt also nicht mehr, wenn man
  zwischen Heften mit unterschiedlichen Seitenformaten wechselt.
* Die Höhe wird automatisch gespeichert (8.5). Die Kachelgröße in der Kachelansicht der Dateiliste bekommt dieselbe
  Einstellmöglichkeit, als eigener Wert.

## 8.4 Einklappbare Spalten

* Der **Dateiexplorer** (linke Spalte: Freigaben + Projekte) lässt sich über einen Pfeil-Knopf am Spaltenrand bzw.
  **Strg+B** einklappen. Eingeklappt bleibt eine schmale Leiste mit Symbolen (Freigaben, Projekte, Dashboard,
  Dubletten, Bildprüfung mit Zähler). Ein Klick auf ein Symbol öffnet den Bereich vorübergehend als Überlagerung,
  ein weiterer Klick oder Esc schließt ihn wieder.
* Die **rechte Spalte** (Vorschau + Editor) lässt sich ebenso einklappen (**Strg+Umschalt+B**), z. B. für reine
  Listenarbeit. Bei Auswahl einer Datei klappt sie nicht ungefragt wieder auf; es gibt einen Hinweis „Editor ist
  eingeklappt“ mit Knopf zum Öffnen.
* Innerhalb der linken Spalte lassen sich die Abschnitte „Freigaben“ und „Projekte“ einzeln ein- und ausklappen.
* Alle Zustände werden automatisch gespeichert (8.5).

## 8.5 Variables Layout mit automatischer Speicherung

* **Spaltenbreiten per Ziehen:** Zwischen den Spalten liegen Trennlinien (Splitter). Durch Ziehen ändert sich die
  Breite, es gibt Mindest- und Höchstbreiten. Doppelklick auf eine Trennlinie stellt den Standard wieder her.
* **Höhen innerhalb der Spalten:** Trennlinie zwischen Vorschau und Editor (alternativ zur festen Vorschauhöhe
  aus 8.3) sowie zwischen „Freigaben“ und „Projekte“ in der linken Spalte.
* **Dateiliste:** Spaltenbreiten (ziehen), Reihenfolge (verschieben), Sichtbarkeit (bereits vorhanden), Sortierung,
  Listen-/Kachelansicht, Kachelgröße.
* **Weitere Fenster:** Breite und Höhe der großen Dialoge (Online-Suche, Auto-Tag-Prüfung, Massenbearbeitungs-
  Vorschau, Dubletten), soweit sie in der Größe veränderbar sind.
* **Automatisch speichern:** jede Änderung wird nach kurzer Verzögerung gespeichert und beim nächsten Öffnen
  wiederhergestellt. Es gibt keinen Speichern-Knopf.
* **Zurücksetzen:** „Layout zurücksetzen“ im Benutzermenü bzw. in den Einstellungen.
* **Vorlagen (Ausbaustufe 2, optional):** „Standard“, „Großer Editor“, „Nur Liste“ als Schnellwahl.
* **Wo gespeichert wird:**
  * mit Windows-Anmeldung **serverseitig pro Benutzer**, damit das Layout auf jedem Rechner gleich ist;
  * ohne Anmeldung **im Browser** (lokaler Speicher), also je Rechner und Browser.
  * Der gespeicherte Stand trägt eine Versionsnummer, wird tolerant geladen (unbekannte oder ungültige Werte werden
    durch Standardwerte ersetzt, Werte auf die Grenzen begrenzt) und kann nie dazu führen, dass die Seite nicht
    mehr bedienbar ist. Passt das gespeicherte Layout nicht in ein kleineres Fenster, wird es proportional verkleinert.
* **Schmale Fenster:** Unterhalb einer Mindestbreite werden die Seitenspalten automatisch eingeklappt (Überlagerung
  statt fester Spalte). Das gespeicherte Layout für breite Fenster bleibt dabei erhalten.

## Technische Umsetzung

* **Aktionskatalog** (`IActionCatalog`, Web): Liste von `ActionDescriptor` (Id, Name, Symbol, Gruppe, Kürzel, Bezug,
  Gefährlich, `Availability(Context) → (Enabled, Reason)`, `ExecuteAsync(Context)`). Der Kontext enthält
  Auswahl, aktuellen Ordner/Projekt, Capabilities, Einstellungen (Comic-Vine-Schlüssel), 7-Zip-Status.
  `SelectionToolbar`, das Kontextmenü, die Befehlspalette und die Kürzelhilfe lesen daraus. Die heutigen Aufrufe in
  `IWorkspaceActions` bleiben die Ausführungsschicht, der Katalog ruft sie auf.
* **Kontextmenü-Komponente** (eigene, positioniert am Mauszeiger, an Fensterränder angepasst, Tastatur und
  Touch, `contextmenu`-Ereignis nur in den genannten Bereichen per kollokiertem JS-Modul abgefangen).
* **Layout-Gerüst:** CSS-Grid mit CSS-Variablen für Spaltenbreiten und Höhen; Splitter-Komponente mit
  Pointer-Events (JS-Modul), die während des Ziehens nur CSS-Variablen ändert (kein Blazor-Rendern pro
  Mausbewegung) und erst beim Loslassen den Wert meldet.
* **`IUserLayoutStore`:** `LayoutState`-Modell (Version, Spalten, Einklappzustände, Vorschauhöhe, Splitterpositionen,
  Dateiliste, Dialoggrößen), Laden/Speichern mit Entprellung (z. B. 500 ms); serverseitig in `comicbaeqqer.db`
  (Tabelle `user_layouts`, Schlüssel = Benutzername) bei Anmeldung, sonst Browser-Speicher über JS-Interop
  (mit Fehlerbehandlung, falls der Speicher blockiert ist).
* Die Vorschauhöhe wirkt auch auf die angefragte Bildgröße (`/api/thumb` mit passender Höhe), damit nicht
  unnötig große Bilder übertragen werden.

## Pakete

| Paket | Inhalt | benötigt |
|---|---|---|
| L1 | Aktionskatalog, neue gruppierte Werkzeugleiste mit „Mehr“-Menü, Befehlspalette um Aktionen erweitern | – |
| L2 | Kontextmenüs für Dateien, Ordner, Projekte, Projekteinträge; Tastatur und Touch; „⋮“-Knopf | L1 |
| L3 | Layout-Gerüst: Splitter, einklappbare Spalten (Strg+B), schmale Fenster, `IUserLayoutStore` mit automatischer Speicherung und Zurücksetzen | – |
| L4 | Seitenvorschau mit fester Höhe, Kachelgröße, Spaltenbreiten/-reihenfolge der Dateiliste und Dialoggrößen speichern | L3 |
| R7 | Review und Browsertest (verschiedene Fenstergrößen, mit/ohne Anmeldung, Tastatur) | alle |

Runden mit zwei parallelen Agenten: L1 + L3, dann L2 + L4, dann R7.

## Offene Fragen an dich

1. **Wo soll das Layout gespeichert werden?** Vorschlag oben: mit Anmeldung pro Benutzer auf dem Server, ohne
   Anmeldung pro Browser. Alternative: immer pro Browser (einfacher, aber auf jedem Rechner neu einzustellen).
2. **Direktknöpfe:** Sind „Speichern“, „Auto-Tag“ und „Online suchen“ die richtigen drei? Oder soll die Auswahl der
   Direktknöpfe gleich einstellbar sein?
3. **Feste Vorschauhöhe oder Trennlinie?** Beides ist geplant und schließt sich nicht aus: feste Höhe als Standard,
   Trennlinie zum Ziehen. Falls dir eins davon reicht, lassen wir das andere weg.
