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
7. **Index:** Einträge fehlender Dateien bleiben im Metadaten-Index stehen (kein automatisches Aufräumen).
8. **Nicht dauerhaft gespeichert** (weil `AppSettings` eingefroren war): Cover-Option im Auto-Tag, Einstellungen der
   Bildbereinigung (Automatisch entfernen, Mindestwerte), gemerkte Auswahl des Cover-Vergleichs (nur im Speicher).
9. **Cover-Vergleich** ist im Dialog „Ausgabe auswählen“ nicht eingebunden (dort fehlt der Dateipfad im Auftrag).
10. **Lücken-Report:** Bereich „Projekt“ fehlt (nur alle / Ordner / Volume-ID).
11. **Tastaturkürzel** sind im Massenbearbeitungsmodus nicht verdrahtet.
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
16. **Eingefrorene Dateien** (Verträge, `AppSettings`, `BatchKind` u. a.) haben mehrere Erweiterungen erzwungen, die als
    Notizen unter `docs/contract-changes/` liegen. Bei Gelegenheit in die Verträge übernehmen und die Dateien freigeben.
17. **Startindex:** Das Autopilot-Skript liegt nur unter `~/.claude/...`; für spätere Arbeit nicht mehr nötig.

## Ideen (nicht geplant)

- Zeitverlauf im Qualitäts-Dashboard (Probleme pro Woche)
- Konfigurierbare Tastaturkürzel
- Reader-Kompatibilitätsprüfung für Komga/Kavita (z. B. `Count`, Serien-Gruppierung)
