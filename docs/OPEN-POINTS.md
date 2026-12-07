# Offene Punkte (Stand 16.10.2026)

Alle Pläne 01–07 sind umgesetzt. Diese Liste sammelt, was bei den Reviews als offen oder abweichend aufgefallen ist.
Die Einzelheiten je Paket stehen in `docs/PROGRESS.md`. Sortiert nach Wichtigkeit.

## Zuerst nach dem Ausprobieren prüfen

1. **Echte Daten:** Der Browsertest lief nur mit erzeugten Beispielarchiven. Comic Vine wurde nie mit einem echten
   API-Schlüssel getestet (nur gegen aufgezeichnete Antworten und einen Fake-Server in Tests). Bitte Auto-Tag, Volume-ID-Suche
   und Cover-Vergleich mit echten Heften probieren.
2. **Linux:** Pfad- und Rechtebehandlung wurde nur durch Lesen des Codes geprüft, nicht auf einem Linux-Server ausgeführt.
   Gleiches gilt für `7zz`/`p7zip`.
3. **7-Zip:** Auf diesem Rechner mit `7z.exe` (26.04) getestet. Die Erkennung der unterstützten Formate (`7z i`) für `7za.exe`,
   `7zr.exe` und Linux-Varianten beruht auf aufgezeichneten bzw. von Hand nachgebauten Ausgaben.

## Funktionale Lücken (klein)

4. **Erledigt (Plan 15 H1):** Ein aus dem Papierkorb zurückgeholtes Bild wird als Seite an der alten Position ins Archiv eingefügt
   (ersetzte Bilder werden zurückgetauscht); nur bei fehlendem Archiv bleibt der Ordner „(Papierkorb)“.
5. **Erledigt (Plan 15 J1):** Bildbereinigungs-Aufträge lassen sich in der Auftragsliste als ganzer Auftrag zurücknehmen („Rückgängig“ holt die entfernten Bilder aller Dateien des Auftrags aus dem Papierkorb, über dieselbe Wiederherstellung wie der Verlauf, also seit H1 als Seite ins Archiv).
6. **Erledigt (Plan 15 H1):** Die Ganze-Version-Wiederherstellung baut die Seitenliste nach Seitenoperationen aus dem aktuellen Archiv neu.
7. **Erledigt (Plan 15 X1):** Einträge fehlender Dateien werden beim Ordner-Scan und per Knopf „Index aufräumen“ (Einstellungen → Speicher) entfernt, nie bei getrennter/leerer Freigabe.
8. **Erledigt (Plan 15 V1):** Cover-Optionen des Auto-Tags, Einstellungen der Bildbereinigung (Automatisch entfernen, Mindestwerte) und die gemerkte Auswahl des Cover-Vergleichs liegen jetzt in `AppSettings` (`AutoTag`, `ImageCleanup`, `CoverCompare`); alte `settings.json` ohne diese Felder lädt mit Standardwerten.
9. ~~**Cover-Vergleich** ist im Dialog „Ausgabe auswählen“ nicht eingebunden (dort fehlt der Dateipfad im Auftrag).~~ Erledigt (Plan 15 J3).
10. **Erledigt (Plan 15 X1):** Lücken-Report mit Bereich „Projekt“ (manuelle Projekte).
11. **Erledigt (Plan 15 X1):** Strg+S / Strg+Enter (Vorschau & Anwenden) und Strg+K (Feldsprung) wirken in der Massenbearbeitung.
    Seit b303087 öffnet auch der Knopf „Speichern“ (Werkzeugleiste, Menüs) dort die Vorschau, statt „Keine Datei zum Speichern
    ausgewählt“ zu melden (im Browser geprüft). Ohne geänderte Felder tun Knopf und Kürzel weiterhin nichts.
12. **Erledigt (Plan 15 J1):** Bildbereinigung (Anwenden, nicht der Trockenlauf) und Dubletten-Entfernung laufen über die allgemeine Auftragsliste (`BatchKind.ImageCleanup`, `BatchKind.RemoveDuplicates`). Die Suche nach Kandidaten (Erkennung) und der Trockenlauf bleiben seitenlokal.
13. **Erledigt (Plan 15 J1):** Auto-Tag hat die Einstellung und den Start-Dialog-Schalter „Archive nach Erfolg aus Liste entfernen“ (blendet erfolgreich getaggte Dateien in der Dateiliste aus, nichts wird gelöscht); der Prüfdialog nimmt „Tags löschen/Auto-Imprint“ aus den Startoptionen des Laufs.

## Nur mit Unit-Tests, nicht im Browser geprüft

14. Lücken-Report, Filter der intelligenten Projekte, feldweise Wiederherstellung mit Konflikthinweis. Es fehlt ein
    lauffähiger Comic-Vine-Testserver für den Browser.

## Technik

15. **Erledigt (Commit 0c76ecb):** Der sporadische Fehler bei zwei gleichzeitigen Sitzungen war ein echter Fehler: Das
    Änderungsprotokoll las das Archiv ohne Pfadsperre, während eine andere Sitzung es austauschte, und wandte das alte
    Inhaltsverzeichnis auf die neue Datei an („size mismatch“). `ZipArchiver` liest das Verzeichnis jetzt bei Fehlern
    neu ein und prüft den Dateistempel am geöffneten Handle. 30 Volllauf-Läufe und 480 belastete Läufe ohne Fehler.
16. **Erledigt (Plan 15 V1):** Die Notizen unter `docs/contract-changes/` sind in die Verträge übernommen (DI-Registrierung von `HistoryRestoreService` und `ITagAndRenameService`, Einstellungen), die Freeze-Regeln sind aufgehoben.

## Neu seit Plan 8–10 (Stand 17.10.2026)

18. **Layout und Menüs:** Das JS (Rechtsklick, Long-Press, Splitter) wurde von R7 im echten Browser geprüft; Touch-Long-Press
    bleibt ungetestet, da kein Touchgerät vorhanden war.
19. **OpenTelemetry:** Duplikatsuche, Bildbereinigung, Bibliotheksablage (mit Formatzusatz), Ordner-Sortierung, Ordneroperationen und Undo haben
    Spans und Metriken (`OperationScope`, Plan 10 Anhang). Der Emitter-Code liegt bereits in `Core`. Offen: Die Preset-Tabelle
    (Ports/Pfade je Produkt) wurde noch nie gegen ein echtes Produkt geprüft; die Spur (`lane`) der Aufträge ergänzt J2 in
    `JobService`.
20. **Formate:** ComicBookLover im RAR-Kommentar wird über eine Heuristik gelesen (kein echtes RAR-Testarchiv). Bestätigungsdialog beim
    Überschreiben fremder Archivkommentare (Editor und Stapelläufe) und Wiederherstellung eines überschriebenen fremden Kommentars
    sind erledigt (Plan 15 H1). Die Tags-Spalte zeigt CR/CIX und CBL jetzt auch ohne neue Indizierung (Plan 15 X1).
21. **Ablage:** **Teilweise erledigt (Plan 15 B1):** Einfache Kopien von Begleitdateien (`cover (1).jpg`, `series - Copy.json`,
    `series.json` mit gleichem Inhalt wie im Ziel) werden bei der Ablage erkannt und in den Papierkorb gelegt, sobald kein anderes
    Heft sie mehr braucht (Schalter „Begleitdateien mitnehmen“). Erledigt mit F1: Der Ordnerbaum folgt den Dateiereignissen, nach
    dem Auto-Tag verschobene Dateien verschwinden sofort aus dem alten Ordner.
22. **Erledigt (Plan 15 B1):** Seriennamen-Zusatz: Die Kurzform mit Klammern (`(Digital)`, `[DE]`) gilt als Zusatz mit Leerzeichen
    (`{series} (Digital)`), der Dialog zeigt „Wird als Zusatz angehängt“; bUnit-Tests für das Feld (Kurzform, Vorlage, ungültig,
    ohne `{series}`).
23. **Erledigt (Plan 15 B1):** Lesefehler in der Vorschau der Ablage nennen den Anzeigepfad statt des absoluten Serverpfads (Plan 11, R10).

## Ideen (nicht geplant)

- Keine offenen Ideen mehr: Zeitverlauf, konfigurierbare Tastaturkürzel und Reader-Kompatibilitätsprüfung sind erledigt (Plan 15 I1).

## Neu seit Plan 14 (Stand 18.10.2026)

* Echter Auto-Tag-Lauf mit „Einsortieren“ (alle vier Schalter-Kombinationen, gemeinsames Rückgängig) nur per Unit-Test geprüft; ebenso Projektansicht und NAS-Pfade.
* Ordnerbaum links aktualisiert sich nach dem Entfernen leerer Ordner erst beim Neuladen (allgemeines Explorer-Verhalten).
* **Erledigt (Plan 15 X1):** Übersicht am Handy stapelt die Spalten (CSS bis 640 px; im Browser noch nicht geprüft).
* **Erledigt (Plan 15 X1):** Fehlertexte ungültiger Vorlagen sind auf Deutsch (Fehlercode im Parser, Übersetzung in Umbenennen-, Tag+Umbenennen- und Einsortieren-Dialog). Offen: Einstellungs-Validierung, Serien-Vorlage im Auto-Tag-Dialog und Bibliotheks-Dialog (B1) sowie Zeilenmeldungen der Vorschauen sind noch englisch.
* **Erledigt (Plan 15 X1):** Die Warnung zu „Umbenennen nach dem Taggen“ verspricht „schon einsortiert“ nur noch, wenn beide Vorlagen denselben Ordner ergeben.
* **Erledigt (Plan 15 X1):** Eine Konfliktzeile mit „mit Nummer anhängen“ zählt nicht mehr zusätzlich als „Ziel existiert“.

## Neu seit Plan 15 (Stand 11.11.2026)

* **Browsertest:** bis auf zwei Punkte erledigt (R13). Offen: das Verhalten, wenn ein langer Hintergrund-Auftrag (große Archive) zugleich mit einem Vordergrund-Speichern läuft, ist nur per Unit-Test geprüft; CB7/RAR nicht im Browser geprüft.
* Kleinigkeiten aus dem Browsertest: Der Titel eines Cover-Laufs nennt nur die erste Datei („Cover austauschen: Lone Lantern …“) und die weiteren Aufträge des Laufs haben keinen eigenen Rückgängig-Knopf (gewollt, Rückgängig am ersten Auftrag nimmt alle zurück); die Meldung „8 Cover/Seite(n) wiederhergestellt“ zählt Papierkorb-Dateien, nicht Archive (4); im Cover-Dialog steht der Hinweis „Kein Online-Cover gefunden“ mit englischem Systemtext.
* Die Konvertierungs-Rückfrage eines Prüfdialog-Schreibvorgangs hält die Vordergrundspur bis zur Antwort an.
* Systemmeldungen (`ex.Message`) in älteren Dialogen (Vorschau, Suche, Verlauf) werden noch nicht durch `MessageText.HideAbsolutePaths` geführt; nur die Plan-15-Stellen sind es.

## Neu seit dem Zusammenführen mit GitHub (Stand 07.12.2026)

* **CI prüfen:** Der erste CI-Lauf auf dem zusammengeführten `main` steht aus. Die Linux-Korrekturen aus PR #14 beruhen auf Plan 14;
  die Tests aus Plan 15 liefen noch nie unter Linux.
* **Plan 16** (Server-Hosting, Update und Rollback) ist nur ein Konzept; Schritte U1–U9 offen.
* Offene Dependabot-Branches auf GitHub (u. a. Docker-Images `dotnet/sdk` und `dotnet/aspnet` 11.0, neue Action-Versionen) prüfen;
  ein Wechsel auf .NET 11 wäre ein eigener Schritt.
