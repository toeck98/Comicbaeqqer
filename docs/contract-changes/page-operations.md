# Vertragsänderungen: page-operations (Paket E3, Plan 07 Abschnitt 7.2)

Alle Änderungen sind additiv.

* Status: umgesetzt (E3; im Code vorhanden, keine Übergangslösung offen).

## IComicArchive (Core/Archives/IComicArchive.cs)

* Neue Members: `RemovePagesAsync(IReadOnlyList<int>, PageOperationOptions, ct)`, `AddPageAsync(byte[], string fileName, int position, ...)`,
  `ReplacePageAsync(int, byte[], string? fileName, ...)`, `MovePageAsync(int from, int to, ...)`; alle liefern `FileResult`.
* Neuer Typ `PageOperationOptions` (MinimumPages = 3, AllowRemovingCover, PreserveLastWriteTime, ExpectedVersion, DryRun).
* Implementiert in `ComicArchive` (Datei `ComicArchive.Pages.cs`) über das bestehende `IArchiver.WriteChanges` (alle Archiver: ZIP, CB7/7z/TAR, Ordner)
  mit `ArchiveChangeSet.Entries`; `IArchiver`/`ArchiveChangeSet` sind unverändert. Verschobene Seiten werden unter dem neuen Namen neu geschrieben
  (Inhalt wandert durch stabile, natürlich sortierte Namens-Slots; Hinzufügen verlängert die Nummerierung, bei Inkonsistenz wird komplett neu nummeriert).
* Ergebnis: Ablehnung = `Skipped` mit `Detail "rejected"` (Archiv bleibt unverändert); schreibgeschützt = `Skipped`/`"read-only"`, RAR = `Unsupported`/`"needs-conversion"` (wie Tags).
* `PageListEditor.Apply` (öffentlich, statisch) hält die `Pages`-Liste konsistent (Index, Anzahl, Cover-Typ, Doppelseite, Lesereihenfolge). Ohne explizite Seitenliste wird nur `PageCount` angepasst.

## Tagging (Änderungsprotokoll, Dateien von E1, additiv)

* Neu: `IPageOperationService` / `PageOperationService` (`History/PageOperationService.cs`), DI-Registrierung in `AddComicBaeqqerChangeLog`
  (eine `TryAddSingleton`-Zeile). Protokolliert vor dem Schreiben (BeginAsync, danach Complete/Discard/Fail); Original-Tags und entfernte/ersetzte Bilder
  (`ChangeBlobKind.TrashImage`) landen im Protokoll bzw. Papierkorb; bei `KeepTrash=false` wird ohne Papierkorb fortgefahren.
* `ChangeAction`: neue Werte `AddImage`, `ReplaceImage`, `MoveImage` (am Ende angehängt; Entfernen nutzt das vorhandene `RemoveImages`).
* `HistorySettings.MinPagesAfterPageEdit` (Standard 3) = einstellbares Minimum.
* `ChangeLogRecording.FinishAsync/RawName` von `private` auf `internal`.

## Offen für die UI (Plan 7.8/7.9)

Die UI ruft `IPageOperationService`; ein `ChangeLogContext`-Scope (Job-ID) wirkt wie bei den anderen Schreibwegen.
