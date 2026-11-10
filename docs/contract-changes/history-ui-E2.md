# Vertragsänderungen: Verlauf-/Protokoll-Oberfläche (Paket E2, Plan 07 Abschnitt 7.1)

Keine Signaturen eingefrorener Dateien wurden geändert.

## Keine DI-Registrierung für den Wiederherstellungsdienst

* Status: umgesetzt (bd6fe5a): `HistoryRestoreService` ist als Singleton in `WebServiceCollectionExtensions` registriert, `HistoryRestoreService.Create(IServiceProvider)` ist entfernt, die Komponenten injizieren den Dienst.

* `HistoryRestoreService` (`src/ComicBaeqqer.Web/Services/HistoryRestoreService.cs`) ist nicht in `WebServiceCollectionExtensions` registriert
  (eingefrorene Datei). Die Komponenten erzeugen ihn mit `HistoryRestoreService.Create(IServiceProvider)` aus den vorhandenen Singletons
  (`IChangeLog`, `IComicArchiveFactory`, `IMetadataFormatRegistry`, `IFileAccessPolicy`). Wunsch (optional): `services.TryAddSingleton<HistoryRestoreService>(HistoryRestoreService.Create)`.

## Verhaltensänderungen im Web-JobService (eigenes Modul)

* Jeder Job läuft in einem `ChangeLogContext`-Scope (`JobId` = Job-Id, `User` = Besitzer): Alle Schreibvorgänge landen mit Job-Id im Änderungsprotokoll
  (Gruppierung nach Job, Job-Rückgängig). Das Aufräumen am Ende eines Scopes übernimmt weiterhin der `MaintenanceService`.
* `JobSnapshot.CanUndo` gilt jetzt für alle tag-schreibenden Jobarten (BulkEdit, AutoTag, RemoveTags, CopyTags, ParseFilenames, ApplyCbl, ApplyMatches),
  nicht nur für die Massenbearbeitung; Grundlage ist `IUndoJournal.CanUndo` (Sicht auf das Änderungsprotokoll).

## Grenzen / Hinweise für E3

* Status: Verhalten unverändert; das Wiedereinfügen von Bildern aus dem Papierkorb ist Plan 15 Paket H1 (15.7, Punkt 4), das Zurücknehmen von Umbenennen/Verschieben gehört nicht zu V1.

* Entfernte Bilder (Papierkorb, `TrashImage`) werden mangels Seitenoperationen (E3) nicht ins Archiv zurückgeschrieben, sondern in den Ordner
  "<Archiv> (Papierkorb)" neben dem Archiv gelegt. Originale vor Konvertierung (`TrashFile`) werden neben die konvertierte Datei kopiert (nie überschrieben).
  Beides ist eine protokollierte Wiederherstellung (`ChangeAction.Restore`). Sobald E3 `AddPage` bereitstellt, kann `HistoryRestoreService.RestoreTrashAsync` Bilder direkt einfügen.
* Umbenennen/Verschieben (`ChangeAction.Rename`) lässt sich nicht über die Oberfläche zurücknehmen (nur Anzeige, Pfadhistorie wird zum Finden verwendet).
