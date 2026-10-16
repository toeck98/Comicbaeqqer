# E6 image review UI: contract wishes

* `BatchKind` has no value for the image cleanup / candidate detection, so the cleanup pages (`/bildbereinigung`) run the
  `IImageCleanupService` jobs themselves (progress, cancel, result on the page) instead of going through `IJobService`.
  Wish: add `BatchKind.ImageCleanup` and `BatchKind.ImageDetection` so the jobs also appear on the Jobs page.
* "Automatisch entfernen", minimum pages and minimum archives are page state (defaults: on, 3, 3); `AppSettings` is frozen, so they are not persisted.
  Wish: an `ImageCleanup` group in `AppSettings` (AutoRemove, MinimumPages, MinArchives) and use in Auto-Tag.
* Start from the explorer selection works through the page (`IWorkspace.Selection`); a toolbar button in `SelectionToolbar`
  (web-explorer-editor) linking to `/bildbereinigung` is still missing.
