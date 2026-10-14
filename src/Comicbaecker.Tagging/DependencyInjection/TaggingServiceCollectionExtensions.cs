using Comicbaecker.Online.Settings;
using Comicbaecker.Tagging.Batch;
using Comicbaecker.Tagging.BulkEdit;
using Comicbaecker.Tagging.Data;
using Comicbaecker.Tagging.Identification;
using Comicbaecker.Tagging.Index;
using Comicbaecker.Tagging.Projects;
using Comicbaecker.Tagging.Volumes;
using Comicbaecker.Tagging.Services;
using Comicbaecker.Tagging.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Comicbaecker.Tagging.DependencyInjection;

/// <summary>DI registration of Comicbaecker.Tagging. FROZEN shared file (owned by nobody).</summary>
public static class TaggingServiceCollectionExtensions
{
    /// <summary>
    /// Registers settings, app database, metadata index, projects, identification, tagging, bulk edit and batch operations.
    /// Requires AddComicbaeckerCore + AddComicbaeckerOnline.
    /// </summary>
    public static IServiceCollection AddComicbaeckerTagging(this IServiceCollection services)
    {
        // Settings (tagging-services). Replaces Online's default settings provider.
        services.TryAddSingleton<ISecretProtector, PlainTextSecretProtector>();
        services.TryAddSingleton<ISettingsStore, JsonSettingsStore>();
        services.Replace(ServiceDescriptor.Singleton<IOnlineSettingsProvider, SettingsOnlineSettingsProvider>());

        // Application database comicbaecker.db (shared infrastructure, complete)
        services.TryAddSingleton<IAppDatabase, AppDatabase>();

        // Metadata index (tagging-data)
        services.TryAddSingleton<IMetadataIndex, MetadataIndex>();
        services.AddSingleton<MetadataIndexingService>();
        services.AddSingleton<IIndexingQueue>(sp => sp.GetRequiredService<MetadataIndexingService>());
        services.AddHostedService(sp => sp.GetRequiredService<MetadataIndexingService>());

        // Projects + reading lists (tagging-data)
        services.TryAddSingleton<IProjectStore, ProjectStore>();
        services.TryAddSingleton<IReadingListMatcher, ReadingListMatcher>();
        services.TryAddSingleton<IVolumeAssignmentStore, VolumeAssignmentStore>();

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
        services.TryAddSingleton<IConvertOperation, ConvertOperation>();
        services.TryAddSingleton<IRemoveTagsOperation, RemoveTagsOperation>();
        services.TryAddSingleton<ICopyTagsOperation, CopyTagsOperation>();
        services.TryAddSingleton<IParseFilenamesOperation, ParseFilenamesOperation>();
        services.TryAddSingleton<IApplyCblOperation, ApplyCblOperation>();
        services.TryAddSingleton<IApplyMatchesOperation, ApplyMatchesOperation>();

        // Startup: create the IFileEventBus subscribers (index, projects, extract cache, thumbnails) eagerly (complete).
        services.AddHostedService<FileEventSubscriberActivator>();
        return services;
    }
}
