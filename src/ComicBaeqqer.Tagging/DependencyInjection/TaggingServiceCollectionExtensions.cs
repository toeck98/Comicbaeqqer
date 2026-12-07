using ComicBaeqqer.Online.Settings;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.BulkEdit;
using ComicBaeqqer.Tagging.Data;
using ComicBaeqqer.Tagging.Duplicates;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Identification;
using ComicBaeqqer.Tagging.ImageCleanup;
using ComicBaeqqer.Tagging.Index;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Tagging.Volumes;
using ComicBaeqqer.Tagging.Services;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ComicBaeqqer.Tagging.DependencyInjection;

/// <summary>DI registration of ComicBaeqqer.Tagging. Shared file (the freeze was lifted with plan 15).</summary>
public static class TaggingServiceCollectionExtensions
{
    /// <summary>
    /// Registers settings, app database, metadata index, projects, identification, tagging, bulk edit and batch operations.
    /// Requires AddComicBaeqqerCore + AddComicBaeqqerOnline.
    /// </summary>
    public static IServiceCollection AddComicBaeqqerTagging(this IServiceCollection services)
    {
        // Settings (tagging-services). Replaces Online's default settings provider.
        services.TryAddSingleton<ISecretProtector, PlainTextSecretProtector>();
        services.TryAddSingleton<ISettingsStore, JsonSettingsStore>();
        services.Replace(ServiceDescriptor.Singleton<IOnlineSettingsProvider, SettingsOnlineSettingsProvider>());

        // Application database comicbaeqqer.db (shared infrastructure, complete)
        services.TryAddSingleton<IAppDatabase, AppDatabase>();

        // Metadata index (tagging-data)
        services.TryAddSingleton<IMetadataIndex, MetadataIndex>();
        services.AddSingleton<MetadataIndexingService>();
        services.AddSingleton<IIndexingQueue>(sp => sp.GetRequiredService<MetadataIndexingService>());
        services.AddHostedService(sp => sp.GetRequiredService<MetadataIndexingService>());

        // Projects + reading lists (tagging-data)
        services.TryAddSingleton<IProjectStore, ProjectStore>();
        services.AddComicBaeqqerSmartProjects();
        services.TryAddSingleton<IReadingListMatcher, ReadingListMatcher>();
        services.TryAddSingleton<IVolumeAssignmentStore, VolumeAssignmentStore>();
        services.TryAddSingleton<ISeriesTemplateStore, SeriesTemplateStore>();
        services.TryAddSingleton<IQualitySnapshotStore, QualitySnapshotStore>();

        // Identification (tagging-identify)
        services.AddHttpClient(QuickTagService.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30));
        services.TryAddSingleton<IImageHasher, ImageHasher>();
        services.TryAddSingleton<IIssueIdentifier, IssueIdentifier>();
        services.TryAddSingleton<IQuickTagService, QuickTagService>();

        // Tagging (tagging-services)
        services.TryAddSingleton<IMetadataPreparer, MetadataPreparer>();
        services.TryAddSingleton<ITaggingService, TaggingService>();

        // Bulk edit (bulk-edit)
        services.TryAddSingleton<IUndoJournal, UndoJournal>();
        services.TryAddSingleton<IBulkEditPresetStore, BulkEditPresetStore>();
        services.TryAddSingleton<IBulkEditService, BulkEditService>();

        // Batch operations (tagging-services)
        services.TryAddSingleton<IAutoTagOperation, AutoTagOperation>();
        services.TryAddSingleton<IRenameOperation, RenameOperation>();
        services.TryAddSingleton<ITagAndRenameService, TagAndRenameService>();
        services.TryAddSingleton<IConvertOperation, ConvertOperation>();
        services.TryAddSingleton<IRemoveTagsOperation, RemoveTagsOperation>();
        services.TryAddSingleton<ICopyTagsOperation, CopyTagsOperation>();
        services.TryAddSingleton<IParseFilenamesOperation, ParseFilenamesOperation>();
        services.TryAddSingleton<IApplyCblOperation, ApplyCblOperation>();
        services.TryAddSingleton<IApplyMatchesOperation, ApplyMatchesOperation>();
        services.TryAddSingleton<ComicBaeqqer.Tagging.Library.IFilingIo, ComicBaeqqer.Tagging.Library.FilingIo>();
        services.TryAddSingleton<ComicBaeqqer.Tagging.Library.ILibraryFilingService, ComicBaeqqer.Tagging.Library.LibraryFilingService>();
        services.TryAddSingleton<ComicBaeqqer.Tagging.Sorting.IFolderSortService, ComicBaeqqer.Tagging.Sorting.FolderSortService>();

        services.TryAddSingleton<ComicBaeqqer.Tagging.Folders.IFolderOperationService, ComicBaeqqer.Tagging.Folders.FolderOperationService>();
        services.TryAddSingleton<ComicBaeqqer.Tagging.Folders.FolderSettingsFollower>();

        // Change log (module change-log, plan 07 7.1): IChangeLog + logging IArchiveConverter decorator (own helper, see docs/contract-changes/change-log.md)
        services.AddComicBaeqqerChangeLog();
        services.AddComicBaeqqerImageCleanup();
        services.AddComicBaeqqerDuplicates();
        services.AddComicBaeqqerGapReport();

        // Version information and update check (plan 16 16.2): no network access unless General.CheckForNewVersion is on or the user asks
        services.AddComicBaeqqerUpdates();

        // Startup: create the IFileEventBus subscribers (index, projects, extract cache, thumbnails) eagerly (complete).
        services.AddHostedService<FileEventSubscriberActivator>();
        return services;
    }
}
