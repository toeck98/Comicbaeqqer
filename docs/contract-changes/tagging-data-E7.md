# tagging-data (E7, smart projects) - additive contract changes

Status: umgesetzt (E7; im Code vorhanden, keine Übergangslösung offen).

Only additions, no existing signature changed:

* `IndexEntry` (Index/IMetadataIndex.cs): new init properties for filter fields (Month, Imprint, Genres, Tags, Characters, Teams,
  Locations, StoryArcs, Credits, Language, AgeRating, ComicFormat, HasFrontCover, ReadOnly, CreatedUtc, IssueNumber); new interface
  `IIndexChangeNotifier` (implemented by `MetadataIndex`).
* `Project` (Projects/IProjectStore.cs): new init properties `Kind` (`ProjectKind`) and `FilterJson`.
* `ProjectStore` ctor: optional last parameter `ISmartProjectEvaluator? smart`; also implements `ISmartProjectService`.
* Schema: `metadata-index` v2 (extra filter columns, `detail_level`) and `projects` v2 (`kind`, `filter_json`) are appended in
  `MetadataIndex.Migrations` / `ProjectStore.Migrations` (v1 stays `AppDatabaseSchema`). `AppDatabaseSchemaTests` now checks that v1 is a prefix.
* `Tagging/DependencyInjection/TaggingServiceCollectionExtensions.cs` (frozen, shared): one added line
  `services.AddComicBaeqqerSmartProjects();` after the `IProjectStore` registration.
