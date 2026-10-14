using Comicbaecker.Core.Archives;
using Comicbaecker.Core.FilenameParsing;
using Comicbaecker.Core.FileSystem;
using Comicbaecker.Core.Metadata;
using Comicbaecker.Core.Results;
using Comicbaecker.Online.Sources;
using Comicbaecker.Tagging.Identification;
using Microsoft.Extensions.Logging;

namespace Comicbaecker.Tagging.Services;

/// <summary>
/// THE single tagging service used by the editor UI, the dialogs and every batch operation (spec 10 §2.6 #9/#456/#755/#480:
/// exactly one identification/apply path; #815: manual match resolution uses the same apply path). All methods:
/// policy-checked paths, per-path locks for writes (KI-REQ-12), per-file error isolation with an explicit status and a
/// message naming the file (KI-REQ-03/04/11), metadata passed by value (no caller object mutated), verified atomic writes
/// via IComicArchive (KI-REQ-02), cancellation via token. Merge order per KI-REQ-01 (MetadataMerger.Compose).
/// Module tagging-services.
/// </summary>
public interface ITaggingService
{
    /// <summary>
    /// Reads the local metadata of a file: all read formats overlaid with the tag merge settings, optional filename data,
    /// optional user edits (spec 07 §6.5 create_local_metadata; per-format errors collected instead of aborting, spec 06 §5.2).
    /// </summary>
    Task<LocalMetadataResult> ReadLocalMetadataAsync(string path, TaggingContext context, ReadMetadataOptions options, CancellationToken cancellationToken);

    /// <summary>
    /// Writes metadata to all write formats in one verified rewrite. Returns Success, Skipped (read-only / dry-run, with reason),
    /// WriteFailed (Detail "modified-externally" when <paramref name="expectedVersion"/> no longer matches, plan 02) or
    /// Unsupported (Detail "needs-conversion" without <see cref="TaggingContext.AllowConversion"/>). With AllowConversion a RAR is
    /// first converted (IArchiveConverter) and the result's NewPath points to the new file (FileEventKind.Moved/Created published).
    /// Empty write-format list -> Skipped "No write formats selected". The caller's object is not mutated.
    /// </summary>
    Task<FileResult> SaveMetadataAsync(string path, GenericMetadata metadata, TaggingContext context, CancellationToken cancellationToken, FileVersion? expectedVersion = null);

    /// <summary>
    /// Editor path "Online suchen" (no write): fetches the issue, post-processes it (MetadataPreparer: CBL on import, HTML
    /// cleanup, notes stamp, auto imprint) and merges it into a COPY of <paramref name="current"/>. Fetch failure -> status
    /// FetchFailed/RateLimited and no metadata (SRC-02).
    /// </summary>
    Task<OnlineMergeResult> FetchAndMergeAsync(GenericMetadata current, OnlineMatchRef match, TaggingContext context, ApplyMatchOptions options, CancellationToken cancellationToken);

    /// <summary>
    /// Applies an online match to a file: read local metadata -> fetch -> prepare -> merge -> write (verified). Used by the
    /// auto-tag review dialog and the batch. FetchFailed -> nothing written (SRC-02, CLI-8).
    /// </summary>
    Task<AutoTagFileResult> ApplyMatchAsync(string path, OnlineMatchRef match, TaggingContext context, ApplyMatchOptions options, CancellationToken cancellationToken);

    /// <summary>
    /// Full auto-tag pipeline for ONE file (spec 09 §7 AutoTagThread per-archive algorithm with all port fixes GD-13..GD-27,
    /// spec 07 §6.9 online_tag, spec 06 §4.1 identify_comic): writability check (read-only -> Skipped, GD-15), read local
    /// metadata, stored issue id / fixed id / quick-tag / classic identifier on a COPY with hints, status mapping (spec 06 §4.2),
    /// apply + write for Success (and LowConfidence when SaveOnLowConfidence). Never throws except OperationCanceledException.
    /// </summary>
    Task<AutoTagFileResult> AutoTagFileAsync(string path, TaggingContext context, AutoTagOptions options, IProgress<AutoTagFileProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Removes the given formats from a file (also unparseable entries, B-08). Read-only -> Skipped with reason (GM-17).</summary>
    Task<FileResult> RemoveTagsAsync(string path, IReadOnlyList<string> formatIds, TaggingContext context, CancellationToken cancellationToken);

    /// <summary>Copies (converts) tags between formats (spec 07 §6.8; read errors -> ReadFailed, CLI-10).</summary>
    Task<FileResult> CopyTagsAsync(string path, CopyTagsOptions options, TaggingContext context, CancellationToken cancellationToken);
}

/// <summary>Default <see cref="ITaggingService"/> (module tagging-services).</summary>
public sealed class TaggingService : ITaggingService
{
    private readonly ILogger<TaggingService> _logger;

    /// <summary>Creates the service.</summary>
    public TaggingService(
        IComicArchiveFactory archives,
        IFilenameParser filenameParser,
        IMetadataSourceRegistry sources,
        IIssueIdentifier identifier,
        IQuickTagService quickTag,
        IMetadataPreparer preparer,
        IArchiveConverter converter,
        IFileEventBus events,
        ILogger<TaggingService> logger)
    {
        Converter = converter;
        Events = events;
        Archives = archives;
        FilenameParser = filenameParser;
        Sources = sources;
        Identifier = identifier;
        QuickTag = quickTag;
        Preparer = preparer;
        _logger = logger;
    }

    /// <summary>Archive factory.</summary>
    public IComicArchiveFactory Archives { get; }

    /// <summary>Filename parser.</summary>
    public IFilenameParser FilenameParser { get; }

    /// <summary>Metadata sources.</summary>
    public IMetadataSourceRegistry Sources { get; }

    /// <summary>Classic identifier.</summary>
    public IIssueIdentifier Identifier { get; }

    /// <summary>Quick-tag.</summary>
    public IQuickTagService QuickTag { get; }

    /// <summary>Online metadata preparation.</summary>
    public IMetadataPreparer Preparer { get; }

    /// <summary>Archive converter (writes into RAR need a confirmed conversion, plan 01).</summary>
    public IArchiveConverter Converter { get; }

    /// <summary>File events (Moved after conversion).</summary>
    public IFileEventBus Events { get; }

    /// <inheritdoc />
    public Task<LocalMetadataResult> ReadLocalMetadataAsync(string path, TaggingContext context, ReadMetadataOptions options, CancellationToken cancellationToken)
    {
        _logger.LogTrace("Read local metadata {Path}", path);
        throw new NotImplementedException("tagging-services: see docs/spec/07-renamer-cbl-cli-settings.md §6.5, docs/spec/06-identification.md §5.2, KI-REQ-01");
    }

    /// <inheritdoc />
    public Task<FileResult> SaveMetadataAsync(string path, GenericMetadata metadata, TaggingContext context, CancellationToken cancellationToken, FileVersion? expectedVersion = null) =>
        throw new NotImplementedException("tagging-services: see docs/spec/08-gui-main-window.md §1.14, docs/plans/01-7zip-integration.md (Schreiben in CBR), docs/plans/02-dateiexplorer.md (Gleichzeitiges Arbeiten), KI-REQ-02, CLI-11");

    /// <inheritdoc />
    public Task<OnlineMergeResult> FetchAndMergeAsync(GenericMetadata current, OnlineMatchRef match, TaggingContext context, ApplyMatchOptions options, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-services: see docs/spec/09-gui-dialogs.md §1 (finish_query), docs/spec/06-identification.md §5.1, SRC-02");

    /// <inheritdoc />
    public Task<AutoTagFileResult> ApplyMatchAsync(string path, OnlineMatchRef match, TaggingContext context, ApplyMatchOptions options, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-services: see docs/spec/09-gui-dialogs.md §9 (save_match), #815, GD-29, CLI-8");

    /// <inheritdoc />
    public Task<AutoTagFileResult> AutoTagFileAsync(string path, TaggingContext context, AutoTagOptions options, IProgress<AutoTagFileProgress>? progress, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-services: see docs/spec/09-gui-dialogs.md §7, docs/spec/06-identification.md §4, docs/spec/07-renamer-cbl-cli-settings.md §6.9");

    /// <inheritdoc />
    public Task<FileResult> RemoveTagsAsync(string path, IReadOnlyList<string> formatIds, TaggingContext context, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-services: see docs/spec/07-renamer-cbl-cli-settings.md §6.7, docs/spec/08-gui-main-window.md §1.15, GM-17");

    /// <inheritdoc />
    public Task<FileResult> CopyTagsAsync(string path, CopyTagsOptions options, TaggingContext context, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-services: see docs/spec/07-renamer-cbl-cli-settings.md §6.8, CLI-10, GM-06");
}
