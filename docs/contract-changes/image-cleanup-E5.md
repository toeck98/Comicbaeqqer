# Vertragsänderungen: Bildbereinigung Kern (Paket E5, Plan 07 Abschnitt 7.10)

Alle Änderungen sind additiv; neue Dateien in `src/ComicBaeqqer.Tagging/ImageCleanup/`.

* **DI:** `AddComicBaeqqerImageCleanup()` (eigene Datei) wird in `TaggingServiceCollectionExtensions.AddComicBaeqqerTagging` aufgerufen (eine Zeile + using).
  Registriert `IPageFingerprintStore`, `IImageListStore`, `IImageCleanupService` als Singletons.
* **Datenbank:** neue Komponente `image-cleanup` (Version 1) mit `page_fingerprints`, `image_blacklist`, `image_whitelist`, `image_review_queue`.
* **Fingerabdrücke:** je Seite exakter SHA-256 + aHash/dHash/pHash (null bei nicht dekodierbaren Bildern), Breite/Höhe, Größe, gültig pro Archivversion
  (Länge + Änderungszeit), folgt Verschieben/Löschen über den Ereignisbus. Auch für den Dublettenfinder (7.11) gedacht.
* **Abgleich:** `ImageMatcher.IsMatch`: gleicher Bytehash oder alle drei Wahrnehmungshashes innerhalb der Schwelle des Eintrags (Standard 4). Gruppierung über 4x16-Bit-Multiindex (Abstand bis 3 exakt).
* **Service (`IImageCleanupService`) für die UI (E6):**
  * `DetectCandidatesAsync(paths, DetectionOptions, progress, ct)` füllt die Warteschlange (`IImageListStore.ListQueueAsync/CountOpenAsync/DecideAsync`).
  * `CleanupAsync(paths, CleanupOptions{AutoRemove, DryRun, MinimumPages, AllowConversion}, progress, ct)` mit einer Job-ID im Änderungsprotokoll;
    `CleanupFileAsync` für Auto-Tag. Ergebnis je Datei als `CleanupOutcome` (Removed, WouldRemove, Marked, CoverProtected, TooFewPages, NeedsConversion, ReadOnly, Failed, Cancelled).
  * `EnumerateArchives(folder, recursive)` für den Ordnerbereich; Projekt/Auswahl übergibt die UI als Pfadliste.
* **Mindestseitenzahl:** `CleanupOptions.MinimumPages` und `HistorySettings.MinPagesAfterPageEdit` (Seitenoperationen) gelten beide, der größere Wert gewinnt.
* **CBR:** ohne `AllowConversion` nur Meldung `NeedsConversion`; mit Zustimmung wird erst nach CBZ konvertiert (Original bleibt) und die Kopie bereinigt.
* **Status: umgesetzt (bd6fe5a):** Die Einstellungen liegen jetzt in `AppSettings.ImageCleanup` (`AutoRemove`, `MinimumPages`, `MinArchives`); die Bildbereinigungsseite lädt und speichert sie. Der Schalter beim Auto-Tag (`CleanupFileAsync`) bleibt ein eigener Punkt (nicht Teil von V1).
* **Ursprünglich offen für E6/spätere Pakete:** Einstellungen (Schalter „Automatisch entfernen“, Mindesthäufigkeit, Parallelität) liegen noch nicht in `AppSettings` (eingefroren), die UI übergibt sie über die Options-Records; Schalter beim Auto-Tag ruft `CleanupFileAsync`.
  Beispielpfade der Warteschlange sind volle Serverpfade (UI wandelt über `IFileAccessPolicy.ToLocation`).
