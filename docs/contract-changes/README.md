# Vertragsänderungen (contract changes)

> **Seit Plan 15 (Paket V1) sind alle Notizen abgearbeitet und die Freeze-Regeln aufgehoben** (siehe `docs/IMPLEMENTATION-PLAN.md` §3).
> Die Notizen bleiben als Verlauf liegen; neue Verträge werden direkt geändert.

Hier melden Module Änderungen an **eingefrorenen Dateien** oder an **öffentlichen Verträgen anderer Module** an
(siehe `docs/IMPLEMENTATION-PLAN.md`, Abschnitt „Regeln für Implementierer“). Niemand ändert solche Dateien selbst.

* Eine Datei pro Modul: `docs/contract-changes/<modul-key>.md` (z. B. `core-archives.md`). Die Datei gehört dem Modul.
* Pro Wunsch ein Abschnitt nach folgendem Muster:

```markdown
## <kurzer Titel>

* Status: offen | umgesetzt (<commit>) | abgelehnt (<Grund>)
* Datei/Typ: src/ComicBaeqqer.Core/Archives/IComicArchive.cs, IComicArchive
* Änderung (exakte Signatur):
  `Task<FileResult> WriteTagsAsync(GenericMetadata metadata, ..., CancellationToken cancellationToken);`
* Grund: <warum der bestehende Vertrag nicht reicht; welche Spec/Plan-Stelle>
* Betroffene Module: core-archives (Implementierung), tagging-services (Aufrufer)
* Übergangslösung bis zur Umsetzung: <z. B. interner Helper im eigenen Ordner>
```

* Der Lead (bzw. die/der Integrationsverantwortliche) setzt angenommene Änderungen auf `main` um, baut die ganze Solution,
  trägt den Commit ein und informiert die betroffenen Module. Danach `main` in den eigenen Worktree übernehmen.
* Bis zur Umsetzung arbeitet das Modul mit einer internen Übergangslösung im eigenen Ordner weiter – niemals mit einer
  lokalen Änderung an der eingefrorenen Datei.
