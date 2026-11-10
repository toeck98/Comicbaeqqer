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

4. **Papierkorb-Wiederherstellung von Bildern:** Ein aus dem Papierkorb zurückgeholtes Bild landet in einem Ordner
   „(Papierkorb)“, statt als Seite wieder ins Archiv eingefügt zu werden.
5. **Bildentfernungs-Jobs** (Bildbereinigung) lassen sich nur pro Datei, nicht als ganzer Job zurücknehmen.
6. **Ganze-Version-Wiederherstellung mit „erzwingen“** kann nach Seitenoperationen eine veraltete Seitenliste zurückbringen.
7. **Erledigt (Plan 15 X1):** Einträge fehlender Dateien werden beim Ordner-Scan und per Knopf „Index aufräumen“ (Einstellungen → Speicher) entfernt, nie bei getrennter/leerer Freigabe.
8. **Erledigt (Plan 15 V1):** Cover-Optionen des Auto-Tags, Einstellungen der Bildbereinigung (Automatisch entfernen, Mindestwerte) und die gemerkte Auswahl des Cover-Vergleichs liegen jetzt in `AppSettings` (`AutoTag`, `ImageCleanup`, `CoverCompare`); alte `settings.json` ohne diese Felder lädt mit Standardwerten.
9. **Cover-Vergleich** ist im Dialog „Ausgabe auswählen“ nicht eingebunden (dort fehlt der Dateipfad im Auftrag).
10. **Erledigt (Plan 15 X1):** Lücken-Report mit Bereich „Projekt“ (manuelle Projekte).
11. **Erledigt (Plan 15 X1):** Strg+S / Strg+Enter (Vorschau & Anwenden) und Strg+K (Feldsprung) wirken in der Massenbearbeitung.
12. **Bildbereinigung/Dubletten-Entfernung** laufen als Jobs auf der Seite statt über die allgemeine Jobliste
    (`BatchKind` war eingefroren); sie stehen aber im Änderungsprotokoll.
13. **Auto-Tag:** „Archive nach Erfolg aus Liste entfernen“ fehlt mangels Vertragsfeld; der Prüfdialog nimmt
    „Tags löschen/Auto-Imprint“ aus den Einstellungen.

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
19. **OpenTelemetry:** Keine Spans/Metriken für Duplikatsuche, Bildbereinigung und Bibliotheksablage; Undo hat nur eine Metrik
    ohne Spans. Die Preset-Tabelle (Ports/Pfade je Produkt) wurde noch nie gegen ein echtes Produkt geprüft. Der Code liegt
    in `Web` statt `Core`.
20. **Formate:** ComicBookLover im RAR-Kommentar wird über eine Heuristik gelesen (kein echtes RAR-Testarchiv). Es fehlt der
    Bestätigungsdialog beim Überschreiben fremder Archivkommentare (nur die Technik dafür ist da) und die Wiederherstellung
    eines überschriebenen fremden Kommentars. Die Tags-Spalte zeigt CR/CIX und CBL jetzt auch ohne neue Indizierung (Plan 15 X1: beim Lesen eines Archivs wird die Index-Zeile nachgezogen).
21. **Ablage:** Einfache Kopien von Begleitdateien werden nicht erkannt; nach dem Auto-Tag verschobene Dateien tauchen im
    alten Ordner nicht mehr auf, bis die Liste neu geladen wird.
22. **Seriennamen-Zusatz (S1):** Kurzform mit Klammern wird als Vorlage behandelt; Tests für das neue Dialogfeld sind dünn.

## Ideen (nicht geplant)

- Zeitverlauf im Qualitäts-Dashboard (Probleme pro Woche)
- Konfigurierbare Tastaturkürzel
- Reader-Kompatibilitätsprüfung für Komga/Kavita (z. B. `Count`, Serien-Gruppierung)

## Neu seit Plan 14 (Stand 18.10.2026)

* Echter Auto-Tag-Lauf mit „Einsortieren“ (alle vier Schalter-Kombinationen, gemeinsames Rückgängig) nur per Unit-Test geprüft; ebenso Projektansicht und NAS-Pfade.
* Ordnerbaum links aktualisiert sich nach dem Entfernen leerer Ordner erst beim Neuladen (allgemeines Explorer-Verhalten).
* **Erledigt (Plan 15 X1):** Übersicht am Handy stapelt die Spalten (CSS bis 640 px; im Browser noch nicht geprüft).
* **Erledigt (Plan 15 X1):** Fehlertexte ungültiger Vorlagen sind auf Deutsch (Fehlercode im Parser, Übersetzung in Umbenennen-, Tag+Umbenennen- und Einsortieren-Dialog). Offen: Einstellungs-Validierung, Serien-Vorlage im Auto-Tag-Dialog und Bibliotheks-Dialog (B1) sowie Zeilenmeldungen der Vorschauen sind noch englisch.
* **Erledigt (Plan 15 X1):** Die Warnung zu „Umbenennen nach dem Taggen“ verspricht „schon einsortiert“ nur noch, wenn beide Vorlagen denselben Ordner ergeben.
* **Erledigt (Plan 15 X1):** Eine Konfliktzeile mit „mit Nummer anhängen“ zählt nicht mehr zusätzlich als „Ziel existiert“.
