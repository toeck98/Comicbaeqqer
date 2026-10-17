using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.Configuration;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Core.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace ComicBaeqqer.Core.DependencyInjection;

/// <summary>
/// DI registration of ComicBaeqqer.Core. FROZEN shared file (owned by nobody): implementers fill the registered classes,
/// they do not change registrations. Need a new service? Use an internal helper inside your own class, or request a change
/// in docs/contract-changes/&lt;module&gt;.md.
/// </summary>
public static class CoreServiceCollectionExtensions
{
    /// <summary>
    /// Binds <see cref="ComicBaeqqerOptions"/> (section "ComicBaeqqer", incl. FileAccess and Tools:SevenZip) and registers all
    /// Core services as singletons.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Root configuration.</param>
    /// <param name="contentRootPath">Content root for relative data directories.</param>
    public static IServiceCollection AddComicBaeqqerCore(this IServiceCollection services, IConfiguration configuration, string contentRootPath)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(ComicBaeqqerOptions.SectionName);
        services.Configure<ComicBaeqqerOptions>(section);
        services.Configure<FileAccessOptions>(section.GetSection(nameof(ComicBaeqqerOptions.FileAccess)));
        services.Configure<SevenZipOptions>(section.GetSection(nameof(ComicBaeqqerOptions.Tools)).GetSection(nameof(ToolsOptions.SevenZip)));

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IAppPaths>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<ComicBaeqqerOptions>>().Value;
            var paths = new AppPaths(options.DataDirectory, contentRootPath, options.Tools.SevenZip.ExtractCacheDirectory);
            paths.EnsureCreated();
            return paths;
        });

        // Text / metadata (core-metadata)
        services.TryAddSingleton<IPublisherRegistry, PublisherRegistry>();

        // Tag formats (core-comicinfo)
        services.AddSingleton<IMetadataFormat>(new ComicInfoFormat(ComicInfoProfile.V21));
        services.AddSingleton<IMetadataFormat>(new ComicInfoFormat(ComicInfoProfile.V20));
        services.AddSingleton<IMetadataFormat, ComicBookInfoFormat>();
        services.TryAddSingleton<IMetadataFormatRegistry, MetadataFormatRegistry>();

        // File system (core-filesystem)
        services.TryAddSingleton<IFileEventBus, FileEventBus>();
        services.TryAddSingleton<IFileAccessPolicy, FileAccessPolicy>();
        services.TryAddSingleton<IPathLockProvider, PathLockProvider>();
        services.TryAddSingleton<ISafeFileOperations, SafeFileOperations>();
        services.TryAddSingleton<IComicFileScanner, ComicFileScanner>();

        // Archives incl. 7-Zip (core-archives). Archiver factories in the order Zip, 7-Zip (RAR/7z/TAR), Folder.
        services.TryAddSingleton<ISevenZipRunner, SevenZipRunner>();
        services.TryAddSingleton<IExtractCache, ExtractCache>();
        services.TryAddSingleton<IArchiveDetector, ArchiveDetector>();
        services.AddSingleton<IArchiverFactory, ZipArchiverFactory>();
        services.AddSingleton<IArchiverFactory, SevenZipArchiverFactory>();
        services.AddSingleton<IArchiverFactory, FolderArchiverFactory>();
        services.TryAddSingleton<IComicArchiveFactory, ComicArchiveFactory>();
        services.TryAddSingleton<IThumbnailService, ThumbnailService>();
        services.TryAddSingleton<IArchiveConverter, ArchiveConverter>();

        // Filename parsing (core-filename-parser)
        services.TryAddSingleton<IFilenameParser, FilenameParser>();

        // Templates / renaming (core-templates-renamer; TemplateEngine, CblTransformer, GtinValidator, ComicVineIdParser and
        // CblReadingListParser are static and need no registration)
        services.TryAddSingleton<IMetadataTemplateFormatter, MetadataTemplateFormatter>();
        services.TryAddSingleton<IFileRenamer, FileRenamer>();

        return services;
    }
}
