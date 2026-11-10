# E6 image review UI: contract wishes

* Status (BatchKind): offen, wird in Plan 15 Paket J1 (15.2) umgesetzt (`BatchKind` ist seit Plan 15 nicht mehr eingefroren).
* `BatchKind` has no value for the image cleanup / candidate detection, so the cleanup pages (`/bildbereinigung`) run the
  `IImageCleanupService` jobs themselves (progress, cancel, result on the page) instead of going through `IJobService`.
  Wish: add `BatchKind.ImageCleanup` and `BatchKind.ImageDetection` so the jobs also appear on the Jobs page.
* Status (settings): umgesetzt (bd6fe5a): `AppSettings.ImageCleanup` (AutoRemove, MinimumPages, MinArchives), geladen und gespeichert von `/bildbereinigung`.
* "Automatisch entfernen", minimum pages and minimum archives are page state (defaults: on, 3, 3); `AppSettings` is frozen, so they are not persisted.
  Wish: an `ImageCleanup` group in `AppSettings` (AutoRemove, MinimumPages, MinArchives) and use in Auto-Tag.
* Status (Toolbar-Knopf): offen, nicht Teil von V1.
* Start from the explorer selection works through the page (`IWorkspace.Selection`); a toolbar button in `SelectionToolbar`
  (web-explorer-editor) linking to `/bildbereinigung` is still missing.
