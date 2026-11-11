# Plan 15 – Aufträge im Hintergrund, Ordner-Operationen, Format-Zusatz und offene Restpunkte

## Ausgangslage (Stand 10.11.2026)

Plan 15 sammelt alles, was noch offen ist: die neuen Ideen aus `docs/IDEAS.md` und die offenen Punkte aus
`docs/OPEN-POINTS.md` (Nummern in Klammern beziehen sich darauf). Nicht enthalten ist nur, was ein Agent nicht leisten kann:
Test mit echtem Comic-Vine-Schlüssel und echten Heften (1), Linux-Server (2), andere 7-Zip-Varianten (3), echtes Touchgerät (18).

Wichtige Stellen im Code heute:
* `JobService` (`src/ComicBaeqqer.Web/Services/JobService.cs`) arbeitet **einen** Auftrag nach dem anderen ab (ein Kanal,
  `SingleReader`). Ein langer Auto-Tag blockiert damit jeden später eingereihten Auftrag.
* `JobState` kennt `Queued, Running, Cancelling, Succeeded, CompletedWithErrors, Failed, Cancelled`. Auto-Tag-Läufe mit
  Dateien, die eine Auswahl brauchen (`NeedsReview`), enden als „Mit Fehlern beendet“ (`JobsText.cs`).
* Nach dem Auto-Tag schreibt der Prüfdialog (`AutoTagReviewDialog`, aufgerufen aus `WorkspaceActions.ReviewAutoTagResultsAsync`)
  die Tags **im Dialog**, der Nutzer wartet auf jeden Schreibvorgang.
* „Cover austauschen“ (`WorkspaceActions.Covers.cs`, `CoverReplaceDialog`, `CoverReplaceService`) geht nur für genau eine
  Datei und schreibt direkt. Für mehrere Dateien gibt es nur „Cover von Comic Vine einsetzen“ (`BatchKind.ReplaceCovers`).
* Ordner lassen sich im Explorer nicht umbenennen oder verschieben (nur „ganzen Ordner in die Bibliothek“, Plan 11).
* Die Regeln „eingefrorene Dateien“ und „nur eigene Dateien“ aus `docs/IMPLEMENTATION-PLAN.md` §3 stammen aus der
  Modulphase. Sie gelten ab Plan 15 **nicht mehr** (siehe V1); die Querschnittsregeln (§3 Nr. 5, 9, 10, 11, 13) bleiben.

---

## 15.1 Aufträge: Status „Benutzeraktion nötig“ (IDEAS)

* Neuer `JobState.NeedsUserAction`, Text **„Benutzeraktion nötig“**, eigene Farbe (Warnfarbe, nicht Fehlerfarbe) und Symbol in
  Auftragsliste, Statusleiste und Toast.
* Gesetzt, wenn ein Auftrag fertig ist, **keine** Datei echt fehlgeschlagen ist und mindestens eine Datei eine Entscheidung braucht
  (Auto-Tag: mehrere Treffer / geringe Übereinstimmung; allgemein: Ergebnis-Status, der `NeedsReview()` erfüllt). Gibt es auch
  echte Fehler, bleibt es „Mit Fehlern beendet“, der Hinweis „n brauchen eine Auswahl“ steht zusätzlich in der Zeile.
* In der Auftragszeile ein Knopf **„Jetzt auswählen“** (ruft `ReviewAutoTagResultsAsync(jobId)`).
* Nach der Auswahl: Sind alle offenen Dateien erledigt (geschrieben oder bewusst übersprungen), wechselt der Auftrag auf
  **„Erfolgreich“**; sonst bleibt er auf „Benutzeraktion nötig“ mit der neuen Restzahl. Übersprungene zählen als erledigt, stehen aber
  in der Zusammenfassung („2 übersprungen“). Der Wechsel geht über eine neue Methode im `IJobService`
  (z. B. `UpdateResults(Guid jobId, IReadOnlyList<FileResult> replaced)`), die den Status neu berechnet und veröffentlicht.
* Projektstatus der Dateien (`project_items.last_status`) wird dabei mit aktualisiert.

## 15.2 Hintergrundaufgaben blockieren den Vordergrund nicht (IDEAS)

* `JobService` bekommt **zwei Spuren**:
  * **Hintergrund** (lange Läufe: Auto-Tag, Umbenennen, Konvertieren, Ablage, Einsortieren, Massenbearbeitung …): wie heute einer
    nach dem anderen.
  * **Vordergrund** (kurze, vom Nutzer direkt ausgelöste Schreibvorgänge: Tags speichern, Auswahl aus dem Prüfdialog übernehmen,
    einzelnes Cover austauschen): eigener Kanal, läuft **parallel** zur Hintergrundspur, intern ebenfalls nacheinander.
  * `JobRequest` bekommt `Lane` (Standard `Background`). Sicherheit kommt weiter aus den Pfadsperren (`PathLockProvider`): Will die
    Vordergrundspur eine Datei schreiben, die der Hintergrund gerade bearbeitet, wartet nur dieser eine Schreibvorgang.
* **Durchsicht** aller Stellen, an denen die Oberfläche auf lange Arbeit wartet (Ergebnis als Abschnitt „Durchsicht 15.2“ unten in
  diesem Plan nachtragen): `IWorkspace` (`_saveGate`, `_persistGate`), `IUiDialogService` (`_queue`), Online-Zugriffe mit Rate-Limit,
  Index-Neuaufbau, Thumbnails. Was den Vordergrund ohne Not blockiert, wird entkoppelt (eigene Sperre statt globaler, Arbeit in die
  Spur verschieben). Was bewusst blockieren muss (z. B. Speichern derselben Datei), bleibt, zeigt aber „wird gespeichert …“.
* Comic-Vine-Rate-Limit: Ein Hintergrund-Auto-Tag darf eine einzelne Online-Suche im Vordergrund nicht auf Minuten blockieren. Die
  Vordergrund-Anfrage bekommt Vorrang beim Rate-Limiter (Warteschlange mit Priorität), sofern das Limit es zulässt.

## 15.3 Tags im Hintergrund speichern (IDEAS)

* **Prüfdialog nach dem Auto-Tag:** Eine Auswahl wird sofort als Vordergrund-Auftrag eingereiht, der Dialog springt ohne Warten zur
  nächsten Datei. Im Dialog je Datei ein kleiner Status (wartet / gespeichert / Fehler mit Text). Schließen geht jederzeit; offene
  Schreibvorgänge laufen weiter. Fehler erscheinen als Toast und in der Auftragszeile.
* Die Folge-Schritte des ursprünglichen Auto-Tag-Laufs (Cover, Umbenennen nach dem Taggen, Bibliothek, Einsortieren) laufen für die
  manuell gewählten Dateien **mit** – mit derselben Auftrags-Id, damit ein Rückgängig alles umfasst. Die Einstellungen dafür
  stammen aus dem ursprünglichen Auftrag (im Ergebnis oder `JobRequest` merken).
* **Editor „Speichern“ / „Speichern und weiter“:** schreibt ebenfalls über die Vordergrundspur. „Speichern und weiter“ wechselt sofort
  zur nächsten Datei. Die gespeicherte Datei ist bis zum Ende gesperrt (Formular zeigt „wird gespeichert …“, schreibgeschützt), nach
  dem Schreiben wird sie neu geladen, falls sie noch angezeigt wird. Ein Fehler zeigt die bisherige Fehlermeldung und lässt die
  Änderungen im Formular wiederherstellen (Formularstand bis zum Erfolg im Speicher halten).
* Ungespeicherte-Änderungen-Abfragen bleiben wie heute.

## 15.4 Cover austauschen als Massenaktion und im Hintergrund (IDEAS, OPEN 9)

* „Cover austauschen …“ ist für **mehrere** Dateien erlaubt. Der Dialog geht die Dateien nacheinander durch (wie der Prüfdialog:
  Datei oben, Vor/Zurück, „Überspringen“). Quellen wie heute (Seite aus dem Archiv, Bilddatei, Comic-Vine-Varianten).
* Zusätzlich eine **Regel für alle**: „Seite n als Cover“ bzw. „erste Seite nach dem jetzigen Cover“, angewandt ohne Einzelauswahl.
* Jede Auswahl wird als Vordergrund-Auftrag eingereiht (Art `ReplaceCovers`, ein gemeinsamer Auftrag pro Dialoglauf, dem die
  Dateien nach und nach hinzugefügt werden – oder je Datei ein Auftrag mit derselben Gruppen-Id; die Umsetzung entscheidet, Hauptsache
  ein Rückgängig für den ganzen Lauf). Der Dialog wartet nie auf das Schreiben.
* Auch das Ein-Datei-Austauschen schreibt über die Spur (Toast „Cover wird ausgetauscht …“, danach „geändert“).
* **(9)** Cover-Vergleich im Dialog „Ausgabe auswählen“ (`IssueSelectionDialog`) einbinden; dazu den Dateipfad in den Auftrag
  (`IssueSelectionRequest`) aufnehmen.

## 15.5 Format-Zusatz beim Verschieben in die Bibliothek (IDEAS)

* Beim „In Bibliothek verschieben“ (Knopfdruck und nach Auto-Tag) wird erkannt, ob ein Heft **TPB**, **One-Shot** oder **Annual** ist,
  und der Zusatz an den Seriennamen gehängt: `Batman (TPB)`, `Batman (One-Shot)`, `Batman Annual (Annual)` wird **nicht** doppelt
  (endet/enthält der Name das Wort schon, kein Zusatz).
* **(Digital)** ist ein eigener, zusätzlicher Zusatz (kombinierbar: `Batman (TPB) (Digital)`). Er wird nie automatisch gesetzt,
  außer eine Option „Digital automatisch erkennen“ ist an (Erkennung über `(Digital)` im Dateinamen oder im Feld Format/ScanInfo).
* **Erkennung** (in dieser Reihenfolge, die erste passende gewinnt):
  1. Feld **Format** der Tags (`TPB`, `Trade Paperback`, `Hardcover`→TPB, `One-Shot`, `Annual`; Vergleich normalisiert).
  2. Seriennamen/Titel mit „Annual“.
  3. Comic-Vine-Daten im Cache: Volume mit genau einem Heft → One-Shot. TPB-Erkennung wie in `docs/spec/testdata/identify-tpb.json`
     (vorhandene Logik wiederverwenden).
  4. Dateiname (`TPB`, `Vol.`/`Volume` + kein Heft, `One-Shot`, `Annual`) über den vorhandenen Dateinamen-Parser.
* **Überschreibbar und manuell:** In der Übersicht der Ablage je Zeile eine Auswahl „Zusatz: automatisch (erkannt: TPB) / keiner / TPB /
  One-Shot / Annual“ und ein Kästchen „Digital“. Oben eine Sammelauswahl für alle markierten Zeilen. Im Automatikmodus (nach Auto-Tag)
  gilt die Erkennung.
* **Wo der Zusatz landet:** im **Seriennamen-Tag** (geschrieben vor dem Verschieben, im Änderungsprotokoll mit derselben Auftrags-Id)
  und damit über `{series}` im Serienordner. Die Zusatz-Erkennung für die Comic-Vine-Suche aus Plan 9.2 (S1) entfernt diese Zusätze
  ebenfalls wieder, damit spätere Suchen nicht verfälscht werden.
* **Einstellungen → Ablage:** „Format-Zusatz anhängen“ (Standard an), Texte der Zusätze anpassbar (Standard `(TPB)`, `(One-Shot)`,
  `(Annual)`, `(Digital)`), „Digital automatisch erkennen“ (Standard aus).

## 15.6 Ordner umbenennen und verschieben (IDEAS)

* Kontextmenü eines Ordners (Baum und Liste): **„Umbenennen …“**, **„Verschieben nach …“** (Ordnerauswahl, nur beschreibbare
  Freigaben, auch zwischen Freigaben), außerdem **„Neuer Ordner …“**.
* Taste F2 auf einem Ordner = Umbenennen.
* Regeln: über `IFileAccessPolicy` (Plan 12 `CheckWritableDirectory`), nie eine Freigabe-Wurzel, einen Download- oder Zielordner der
  Bibliothek umbenennen/verschieben (dafür Hinweis „in den Einstellungen ändern“). Ziel existiert → abbrechen mit Meldung, kein
  Zusammenführen. Groß-/Kleinschreibungs-Umbenennung unter Windows funktioniert (Zwischenname). Gesperrte Dateien im Ordner (laufender
  Auftrag) → Meldung, nichts verschoben.
* Verschieben über Freigaben = Kopieren + Prüfen + Löschen (vorhandene sichere Dateioperationen), mit Fortschritt als Auftrag.
* Danach: Index, Projekte, Thumbnails, Entpack-Cache, gemerkte Ordner (Serienzusatz pro Ordner, Plan 9.2) über `IFileEventBus` auf die
  neuen Pfade umstellen; Baum und Liste aktualisieren sich sofort (kein Neuladen).
* Änderungsprotokoll: neue Aktionen „Ordner umbenannt“ / „Ordner verschoben“, rückgängig machbar.
* Gleiche Baum-Aktualisierung auch nach „leere Ordner entfernen“ (Plan 14, Restpunkt) und nach dem Verschieben durch den Auto-Tag (21).

## 15.7 Restpunkte aus den Reviews

**Verlauf und Papierkorb (H):**
* (4) Ein aus dem Papierkorb geholtes **Bild** wird wieder als Seite ins Archiv eingefügt (an der alten Position, über die
  Seitenoperationen), statt in einen Ordner „(Papierkorb)“ gelegt zu werden. Ist das Archiv inzwischen weg, bleibt der heutige Weg.
* (6) „Ganze Version wiederherstellen“ mit „erzwingen“ nach Seitenoperationen: Seitenliste aus dem aktuellen Archiv neu bilden statt
  die alte zu übernehmen; Test dafür.
* (20) Bestätigungsdialog vor dem Überschreiben eines **fremden Archivkommentars** und Wiederherstellung eines überschriebenen fremden
  Kommentars aus dem Änderungsprotokoll.

**Aufträge (J):**
* (12) Bildbereinigung und Dubletten-Entfernung laufen über die allgemeine Auftragsliste (neue `BatchKind`-Werte).
* (5) Bildentfernungs-Aufträge lassen sich als **ganzer Auftrag** zurücknehmen.
* (13) Auto-Tag: „Archive nach Erfolg aus der Liste entfernen“ (Einstellung + Schalter im Start-Dialog). Der Prüfdialog nimmt „Tags
  löschen/Auto-Imprint“ aus dem Start-Dialog des Laufs statt aus den Einstellungen.

**Einstellungen und Verträge (V):**
* (16) Die Notizen unter `docs/contract-changes/` in die Verträge übernehmen (was noch als Übergangslösung im Code steckt, sauber
  umsetzen), danach die Freeze-Regeln in `docs/IMPLEMENTATION-PLAN.md` als aufgehoben markieren.
* (8) Dauerhaft speichern: Cover-Option im Auto-Tag, Einstellungen der Bildbereinigung (Automatisch entfernen, Mindestwerte), gemerkte
  Auswahl des Cover-Vergleichs. Laden tolerant (alte `settings.json`).
* (17) Hinweis auf das Autopilot-Skript aus `OPEN-POINTS.md` entfernen.

**Kleinere Lücken (X):**
* (7) Index: Einträge fehlender Dateien beim nächsten Ordner-Scan bzw. per Knopf „Index aufräumen“ entfernen (nur wenn die Freigabe
  erreichbar ist; nicht bei getrennter NAS-Freigabe).
* (10) Lücken-Report: Bereich „Projekt“.
* (11) Tastaturkürzel im Massenbearbeitungsmodus verdrahten.
* (20) Tags-Spalte zeigt CR/CIX und CBL ohne neue Indizierung (beim Lesen eines Archivs den Index nachziehen).
* (21) Einfache Kopien von Begleitdateien (`cover (1).jpg`, `series.json` gleich Inhalt) bei der Ablage erkennen.
* (22) Serienzusatz: Kurzform mit Klammern (`(Digital)`) wird als Zusatz, nicht als Vorlage behandelt; bUnit-Tests für das Dialogfeld.
* Plan 14: Übersicht am Handy ohne seitliches Scrollen (Spalten untereinander), Fehlertexte ungültiger Vorlagen auf Deutsch (Parser
  liefert Fehlercode, Oberfläche übersetzt; gilt auch im Umbenennen-Dialog), Warnung „schon einsortiert“ richtig formulieren, eine
  Konfliktzeile mit „mit Nummer anhängen“ nicht doppelt zählen.
* Plan 11 (R10): Lesefehler in der Vorschau zeigen den Anzeigepfad statt des absoluten Serverpfads.

**OpenTelemetry (O):**
* (19) Spans und Metriken für Duplikatsuche, Bildbereinigung, Bibliotheksablage, Einsortieren, Ordner-Operationen; Spans für Undo.
  Die neuen Aufträge (15.1–15.4) bekommen die Spur (`lane`) als Attribut. Verschieben des Telemetrie-Codes von `Web` nach `Core`, soweit
  es nichts aus `Web` braucht.

**Testbarkeit (T):**
* (14) Ein **Comic-Vine-Testserver** für die Entwicklung: kleiner Fake-Server (eigenes Projekt unter `tools/` oder ein Endpunkt in
  `Web`, nur im Profil `Development` und nur mit Umgebungsvariable), der aufgezeichnete Antworten aus den vorhandenen Fixtures
  (`talker-comicvine-fixtures.json` u. a.) ausliefert und die Basis-URL von Comic Vine ersetzt. Mit Beispielarchiven, die zu den
  Fixtures passen (eindeutiger Treffer, mehrere Treffer, kein Treffer, TPB, Annual, One-Shot). Startanleitung in `README.md`.
  Damit lassen sich Auto-Tag, Prüfdialog, Lücken-Report, intelligente Projekte und die Auto-Tag-Kette mit Ablage/Einsortieren im
  Browser prüfen.

## 15.8 Ideen (aus „nicht geplant“)

* Zeitverlauf im Qualitäts-Dashboard: Probleme pro Woche (aus dem Änderungsprotokoll/Index), einfaches Liniendiagramm.
* Konfigurierbare Tastaturkürzel: Einstellungs-Tab „Tastatur“, Liste aller Aktionen aus `ActionCatalog`, Belegung ändern, Konflikte
  anzeigen, zurücksetzen. Baut auf (11) auf.
* Reader-Kompatibilitätsprüfung für Komga/Kavita: Prüfregeln (z. B. `Count` gesetzt, Serien-Gruppierung einheitlich, Volume/Jahr,
  ComicInfo vorhanden) als eigene Kategorie im Qualitäts-Dashboard.

---

## Pakete

| Paket | Inhalt | benötigt |
|---|---|---|
| V1 | Verträge übernehmen und Freeze aufheben (16), Einstellungen dauerhaft (8), Hinweis (17) | – |
| F1 | Ordner umbenennen/verschieben/neu (15.6), Baum-Aktualisierung (Plan 14, 21) | – |
| T1 | Comic-Vine-Testserver mit passenden Beispielarchiven (15.7 T) | – |
| J1 | `JobState.NeedsUserAction` (15.1), Bildbereinigung/Dubletten in die Auftragsliste (12), ganzer Auftrag rückgängig (5), Auto-Tag „aus Liste entfernen“ und Prüfdialog-Optionen (13) | V1 |
| B1 | Format-Zusatz (15.5), Begleitdatei-Kopien (21), Serienzusatz Kurzform + Tests (22), Anzeigepfad in der Vorschau | V1 |
| H1 | Bild als Seite zurück (4), erzwungene Wiederherstellung (6), fremder Archivkommentar (20) | V1 |
| J2 | Zwei Spuren und Durchsicht (15.2), Tags im Hintergrund speichern (15.3) | J1 |
| X1 | Index aufräumen (7), Lücken-Report Projekt (10), Kürzel Massenbearbeitung (11), Tags-Spalte (20), Restpunkte Plan 14 | V1 |
| O1 | OpenTelemetry (19) | J1, B1, F1 |
| J3 | Cover-Massenaktion im Hintergrund (15.4), Cover-Vergleich in „Ausgabe auswählen“ (9) | J2 |
| I1 | Ideen (15.8) | X1 |
| R13 | Review und Browsertest mit dem Comic-Vine-Testserver: Auto-Tag mit Auswahl im Hintergrund, Status „Benutzeraktion nötig“ → „Erfolgreich“, Vordergrund während eines langen Auftrags, Cover-Massenaktion, Format-Zusatz, Ordner-Operationen mit Rückgängig, 375 px | alle |

**Wellen** (Pakete einer Welle berühren möglichst verschiedene Dateien und laufen parallel, je in einem eigenen Worktree):
1. V1, F1, T1
2. J1, B1, H1
3. J2, X1, O1
4. J3, I1
5. R13

## Annahmen, die du ändern kannst

1. Der Format-Zusatz landet im **Seriennamen-Tag** (und damit im Ordnernamen), nicht nur im Ordnernamen.
2. „(Digital)“ wird standardmäßig **nicht** automatisch erkannt, nur von Hand gesetzt.
3. Übersprungene Dateien im Prüfdialog zählen als erledigt; der Auftrag wird dann „Erfolgreich“.
4. Nach einer manuellen Auswahl laufen Cover, Umbenennen, Bibliothek und Einsortieren des ursprünglichen Laufs für diese Dateien mit.
5. Die Vordergrundspur läuft parallel zur Hintergrundspur; innerhalb jeder Spur nacheinander.
6. Ordner werden nie zusammengeführt; ist das Ziel schon da, wird abgebrochen.
7. Der Comic-Vine-Testserver ist nur in der Entwicklung aktiv und wird nie mit ausgeliefert.

---

## Durchsicht 15.2 (Paket J2)

Ergebnis der Durchsicht aller Stellen, an denen die Oberfläche auf lange Arbeit wartet:

| Stelle | Befund | Entscheidung |
|---|---|---|
| `JobService` (ein Kanal) | Ein langer Auto-Tag blockierte jeden später eingereihten Auftrag. | Zwei Spuren (`JobRequest.Lane`, Standard Hintergrund). Vordergrund läuft parallel, jede Spur nacheinander. Die Auftragszeile zeigt „· Vordergrund“. |
| `IWorkspace._saveGate` | Hielt die globale Speichern-Sperre über Prüfung, Schreiben und Neulesen; Speichern wartete im Dialog. | Bleibt als Schutz des blockierenden `SaveCurrentAsync` (Aufrufer „Speichern“ im Dirty-Dialog bleiben wie heute). Der Editor schreibt über die Vordergrundspur (`PrepareSave` / `WriteSnapshotAsync` / `CompleteSaveAsync`); je Datei gilt eine eigene Markierung „wird gespeichert“ statt einer globalen Sperre. Dieselbe Datei bleibt bewusst gesperrt (schreibgeschütztes Formular, „wird gespeichert …“). |
| `IWorkspace._persistGate` | Serialisiert nur das Schreiben der Format-Auswahl (entprellt, kurz). | Unverändert, blockiert nichts Langes. |
| `IUiDialogService._queue` | Dialoge werden bewusst nacheinander gezeigt (ein modaler Dialog zur Zeit). | Unverändert. Rückfragen einer Spur (Konvertieren, Konflikt) reihen sich dort ein; Toasts (`Notify`) laufen nicht über diese Warteschlange. |
| Prüfdialog (`AutoTagReviewDialog`) | Wartete auf jedes Schreiben (Tags, Rate-Limit). | Wählt in die Vordergrundspur ein und springt weiter; Status je Datei. |
| Comic-Vine-Rate-Limit | Ein Hintergrund-Auto-Tag konnte eine Online-Suche im Vordergrund minutenlang verdrängen. | `RateLimitPriority` (Hintergrund / Vordergrund, ambient über `RateLimitPriorityContext`; `JobService` setzt Hintergrund für Hintergrundspur-Aufträge). Hintergrund-Anfragen überlassen einen freien Platz einer wartenden Vordergrund-Anfrage des gleichen Buckets (Wiedervorlage nach 100 ms); das Limit selbst bleibt unverändert. |
| Index-Neuaufbau, Thumbnails | Laufen bereits auf eigenen Hintergrundarbeitern (`IFileSet`), blockieren die Oberfläche nicht. | Unverändert. |
| Telemetrie | `JobScope` hatte kein Spur-Attribut. | `job.lane` (`background` / `foreground`) über `JobLaneContext`. |

Offen: Einzel-Cover austauschen (15.4, Paket J3) schreibt noch direkt.
