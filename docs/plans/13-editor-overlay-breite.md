# Plan 13 – Editor als Overlay: richtige Breite und breiter ziehen

## Ausgangslage (Stand 18.10.2026)

* Ist die rechte Spalte (Vorschau + Tag-Editor) **eingeklappt**, öffnet der Stift in der schmalen Leiste rechts den Editor als
  **Overlay**. Das passiert immer, wenn das Browserfenster **schmaler als 960 px** ist (`LayoutLimits.NarrowBreakpoint`, dann klappen
  beide Seitenspalten automatisch ein), oder wenn man die Spalte selbst eingeklappt hat (Strg+Umschalt+B).
* **Fehler:** Das Overlay ist dann nur etwa 20–30 px breit (nur Innenabstand und Scrollbalken sichtbar, siehe Screenshot vom
  18.10.2026). Es lässt sich auch nicht breiter ziehen. Bei breitem Fenster und ausgeklappter Spalte tritt das nicht auf, deshalb wirkt
  es, als hinge es von der Fensterbreite ab.
* **Ursache (aus dem Code, im Browser zu bestätigen):**
  * Overlay und Leiste tragen beide die Klasse `cb-col-right` (`WorkspaceFrame.razor`, Z. 87 und 93/150). `app.css` setzt dafür
    `.cb-workspace > .cb-col-right { grid-column: 5; }`.
  * Ein **absolut positioniertes** Grid-Kind mit fester `grid-column` nimmt als Bezugsrahmen **nur diese Grid-Spalte** (CSS Grid,
    Abschnitt „Absolute Positioning“), hier die 44 px breite Leiste, nicht das ganze Workspace-Grid.
  * `.cb-overlay-right { right: 48px; width: min(var(--cb-right), calc(100% - 64px)); }` ergibt damit `min(…, 44px − 64px)` → Breite 0;
    übrig bleiben `pa-2` und der Scrollbalken.
  * Dasselbe gilt für das linke Overlay (`cb-col-left` → `grid-column: 1`, Freigaben/Projekte über die linke Leiste). Mit beheben.
  * Für das Overlay gibt es **keinen Splitter**; die Breite kommt nur aus `--cb-right` bzw. `--cb-left`.

## 13.1 Overlay in voller Breite berechnen

* Das Overlay bezieht seine Position auf das **ganze Workspace-Grid**, nicht auf die Leistenspalte. Vorschlag: in `app.css`
  `.cb-workspace > .cb-overlay { grid-column: 1 / -1; }` (Spezifität muss die Regeln `.cb-workspace > .cb-col-left/right` schlagen,
  Reihenfolge in der Datei beachten), oder alternativ eigene Klasse ohne `cb-col-*` für den Overlay-Zustand. Die Umsetzung wählt die
  sauberere Variante und begründet sie im Kommentar.
* Breite rechts: `min(var(--cb-right), calc(100% - 64px))` mit `100%` = Workspace-Breite, also gespeicherte Editorbreite, höchstens
  Fensterbreite minus Leiste und Rand. Mindestens `LayoutLimits.RightMin` (260 px), solange das Fenster das hergibt.
  Links analog mit `--cb-left`.
* Im schmalen Modus soll das Overlay die **gespeicherte** Breite verwenden (`LayoutState.RightWidth`/`LeftWidth`), nicht eine für das
  breite Layout geschrumpfte. `EffectiveLayout.Compute` schrumpft heute nur im breiten Modus; das so belassen und im Test absichern.

## 13.2 Overlay breiter und schmaler ziehen

* Am **inneren Rand** des Overlays (beim rechten Overlay der linke Rand, beim linken der rechte) gibt es einen Zieh-Griff, gleich
  aussehend und gleich bedienbar wie die vorhandenen Splitter (`Splitter`-Komponente: Maus, Touch, Pfeiltasten, Doppelklick =
  Standardbreite, `aria-label` „Breite von Vorschau und Editor“ bzw. „Breite der Seitenleiste“).
* Der Griff ändert dieselbe gespeicherte Breite wie der Splitter im breiten Layout (`Controller.SetRightWidth` / `SetLeftWidth`), mit
  denselben Grenzen (`RightMin`–`RightMax`, `LeftMin`–`LeftMax`), zusätzlich begrenzt auf Fensterbreite minus 64 px. So bleibt
  die Breite erhalten, wenn man das Fenster wieder breiter macht oder die Spalte ausklappt.
* Während des Ziehens schließt ein Klick auf den abgedunkelten Hintergrund (Scrim) das Overlay **nicht** (Mausloslassen über dem
  Scrim darf kein Schließen auslösen).

## 13.3 Prüfen weiterer Stellen

* Weitere Elemente mit `position: absolute` innerhalb von `.cb-workspace`, die eine `cb-col-*`-Klasse tragen, auf denselben Fehler
  durchsehen (z. B. Kontextmenü-Host, Drop-Zonen). Gefundene Stellen mit beheben.
* Mobile Ansicht (Breite < 600 px): Overlay füllt bis auf Leiste und Rand die Breite; Editor bleibt bedienbar (Felder untereinander).

## Technische Umsetzung

* `src/ComicBaeqqer.Web/wwwroot/app.css`: Overlay-Regeln wie in 13.1, Kommentar mit dem Grund (Bezugsrahmen bei absolut
  positionierten Grid-Kindern).
* `src/ComicBaeqqer.Web/Components/Shell/WorkspaceFrame.razor`: Overlay-Klassen ggf. anpassen; im Overlay-Zustand einen
  `Splitter` (oder eine Variante davon) am inneren Rand einblenden. `Splitter` braucht dafür evtl. einen Parameter für den Bezug
  (Overlay statt Grid-Spalte); bestehende Splitter dürfen sich dadurch nicht ändern.
* `LayoutLimits`/`EffectiveLayout`: nur falls für die Begrenzung auf die Fensterbreite nötig; gespeicherte Werte bleiben unberührt.

**Tests:**
* bUnit: Im schmalen Modus mit offenem Editor-Overlay trägt das Overlay die Overlay-Klassen und **keine** feste Grid-Spalte bzw. die
  neue Regel greift; der Overlay-Griff ist vorhanden und ruft `SetRightWidth` mit begrenztem Wert auf; links analog.
* `EffectiveLayout`: schmaler Modus liefert die gespeicherten Breiten.
* **Browsertest (Pflicht, CSS lässt sich mit bUnit nicht messen):** Fenster auf 900 px und 375 px stellen, Datei wählen, Stift in der
  rechten Leiste → Overlay ist ≥ 260 px breit (bzw. Fensterbreite − 64 px), Tags lassen sich bearbeiten, Griff zieht breiter und
  schmaler, Breite bleibt nach Neuladen erhalten. Dasselbe für das linke Overlay (Freigaben, Projekte). Bei breitem Fenster mit selbst
  eingeklappter Spalte ebenfalls prüfen. Screenshots vorher/nachher im Review festhalten.

## Pakete

| Paket | Inhalt | benötigt |
|---|---|---|
| L1 | 13.1–13.3: Overlay-Breite korrigieren (rechts und links), Zieh-Griff am Overlay, Tests | – |
| R11b | Review und Browsertest in mehreren Fensterbreiten (375, 900, 1280 px), rechts und links, Tastatur am Griff | L1 |

Ein Agent für L1, danach ein Review-Agent. Unabhängig von Plan 12, kann parallel laufen.

## Annahmen, die du ändern kannst

1. Overlay und ausgeklappte Spalte teilen sich **eine** gespeicherte Breite.
2. Das Overlay bleibt ein Overlay (es schiebt die Dateiliste nicht zur Seite).
3. Die Grenze von 960 px für das automatische Einklappen bleibt unverändert.
