# E10 - Umbenennen beim Taggen (Plan 07 §7.6)

Additive Aenderungen, keine bestehende Signatur wurde veraendert.

* Neu `Tagging/Services/TagAndRenameService.cs`: `ITagAndRenameService` (Preview, SaveAndRename, AutoTagAndRename, RenameAfterTags),
  `TagRenameBatch.RenameWrittenAsync` (zweiter Schritt fuer Auto-Tag und Massenbearbeitung). Nicht in der eingefrorenen DI-Datei
  registriert; erzeugt ueber `TagAndRenameService.Create(IServiceProvider)` (wie `HistoryRestoreService`).
* `FileRenameSettings` (E9-Bereich, Modul tagging-services): neue Felder `RenameAfterTagging` (Schalter) und `RenameAfterTaggingTemplate`.
* `WorkspaceState`: zwei optionale Konstruktorparameter am Ende (`ITagAndRenameService? tagAndRename`, `IServiceProvider? services`).
* Ein Protokolleintrag fuer beide Schritte: der Tag-Schritt schreibt wie bisher seinen Eintrag, das Umbenennen wird nicht separat protokolliert,
  sondern ueber das `FileMoved`-Ereignis im Pfadverlauf des Protokolls (Projekte, Index und Wiederherstellen folgen der Datei). Das Zuruecknehmen
  des Eintrags stellt die Tags unter dem neuen Namen wieder her; das Umbenennen selbst bleibt (wie in E2 dokumentiert) nicht rueckgaengig.
* Auto-Tag: die Umbenennung laeuft als zweiter Schritt nach dem Lauf (Bestaetigung mit Vorlagenname vorher); eine gemeinsame Vorschau vor dem
  Schreiben ist dort nicht moeglich, weil die Treffer erst waehrend des Laufs feststehen. Nachtraegliche Treffer-Pruefung (ApplyMatches) benennt nicht um.
