# Vertragsänderungen: change-log (Paket E1, Plan 07 Abschnitt 7.1)

## DI-Registrierung des Änderungsprotokolls

* Status: umgesetzt (E1; Freigabe der Dateien mit Plan 15 V1 aufgehoben)
* Datei/Typ: `src/ComicBaeqqer.Tagging/DependencyInjection/TaggingServiceCollectionExtensions.cs`, `AddComicBaeqqerTagging`
* Änderung: eine Zeile `services.AddComicBaeqqerChangeLog();` (plus `using ComicBaeqqer.Tagging.History;`). Die Registrierung selbst
  (IChangeLog, Aktivator als Hosted Service, Decorator um `IArchiveConverter`) liegt im modul-eigenen Helper
  `History/ChangeLogServiceCollectionExtensions.cs`.
* Grund: kein modul-eigener DI-Helper vorhanden.
* Betroffene Module: alle (nur Registrierung).

## Nicht-brechende Erweiterungen fremder Dateien (additiv, siehe SCOPE von E1)

* Status: umgesetzt (E1; alle Erweiterungen sind im Code, Stand Plan 15 V1 geprüft: keine Übergangslösung mehr offen)

* `AppSettings.History` (`HistorySettings`: MaxLogSizeMb 5120, MaxTrashSizeMb 10240, KeepTrash true, DeleteOldEntries false, MaxAgeDays 365).
* `TaggingService`, `RenameOperation`, `BulkEditService`: ein optionaler letzter Konstruktorparameter `IChangeLog? changeLog = null`
  (null = nicht protokollieren, bestehende Aufrufer bleiben gültig).
* `UndoJournal` (öffentliche Schnittstelle `IUndoJournal` unverändert) ist jetzt eine Sicht auf das Änderungsprotokoll;
  Konstruktor `UndoJournal(IChangeLog, IComicArchiveFactory)`. `BulkEditSettings.UndoRetentionDays/UndoMaxSizeMb` werden nicht mehr
  ausgewertet (Aufbewahrung nach Größe über `AppSettings.History`); `<DataDirectory>/undo` wird nicht mehr beschrieben.
* `MaintenanceService` (Web): neuer Schritt "change log" (`IChangeLog.CleanupAsync`), Konstruktor um `IChangeLog` erweitert.
* `ChangeLogContext` (ambienter Scope mit Job-ID, Benutzer, Aktions-Überschreibung, Papierkorb-Schalter): Der Job-Runner (Web) sollte
  `IChangeLog.BeginScope(new ChangeLogScope { JobId = ..., User = ... })` um jeden Job legen; am Ende des Scopes läuft das Aufräumen.

## Hinweise für E2/E3/E14

* Wiederherstellen ganzer Versionen: Blobs per `IChangeLog.GetBlobsAsync` + `ReadBlobAsync`, danach `ChangeLogRecording.RecordTagWriteAsync(..., ChangeAction.Restore, ...)`.
* Seitenoperationen (E3) protokollieren über `BeginAsync` + `AttachBlobAsync` (Papierkorb, `ChangeBlobKind.TrashImage/TrashFile`) + `CompleteAsync`.
* Verbrauchsanzeige (E14): `IChangeLog.GetUsageAsync`, Grenzen `GetLimits`, Rückfrage beim Verkleinern `PreviewCleanupAsync`, Job-Prüfung `CheckJobFitAsync`.
