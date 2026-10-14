using Comicbaecker.Core.Archives;
using Comicbaecker.Core.FilenameParsing;
using Comicbaecker.Core.FileSystem;
using Comicbaecker.Core.Renaming;
using Comicbaecker.Tagging.Services;

namespace Comicbaecker.Tagging.Batch;

/// <summary>Auto-tag batch (spec 09 §5/§7, spec 07 §6.9/§6.12; per file ITaggingService.AutoTagFileAsync). Summary counts all statuses incl. ReadFailed/Skipped (GD-14/15). Module tagging-services.</summary>
public interface IAutoTagOperation : IBatchOperation<AutoTagBatchOptions>
{
}

/// <summary>Convert/export batch (spec 07 §6.11, spec 08 §1.15, plan 01; per file IArchiveConverter). Module tagging-services.</summary>
public interface IConvertOperation : IBatchOperation<ConvertBatchOptions>
{
}

/// <summary>Remove-tags batch (spec 07 §6.7, spec 08 §1.15). Module tagging-services.</summary>
public interface IRemoveTagsOperation : IBatchOperation<RemoveTagsBatchOptions>
{
}

/// <summary>Copy-tags batch (spec 07 §6.8, spec 08 §1.15). Module tagging-services.</summary>
public interface ICopyTagsOperation : IBatchOperation<CopyTagsBatchOptions>
{
}

/// <summary>Parse-filenames batch: merge filename metadata into tags and write. Module tagging-services.</summary>
public interface IParseFilenamesOperation : IBatchOperation<ParseFilenamesBatchOptions>
{
}

/// <summary>Apply-CBL batch: read, CblTransformer.Apply, write. Module tagging-services.</summary>
public interface IApplyCblOperation : IBatchOperation<ApplyCblBatchOptions>
{
}

/// <summary>Apply-matches batch (review queue): ITaggingService.ApplyMatchAsync per path. Module tagging-services.</summary>
public interface IApplyMatchesOperation : IBatchOperation<ApplyMatchesBatchOptions>
{
}

/// <summary>Default <see cref="IAutoTagOperation"/> (module tagging-services).</summary>
public sealed class AutoTagOperation(ITaggingService tagging) : IAutoTagOperation
{
    /// <summary>Tagging service.</summary>
    public ITaggingService Tagging { get; } = tagging;

    /// <inheritdoc />
    public BatchKind Kind => BatchKind.AutoTag;

    /// <inheritdoc />
    public Task<BatchResult> RunAsync(IReadOnlyList<string> paths, AutoTagBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-services: see docs/spec/09-gui-dialogs.md §5, §7, GD-13..GD-27, KI-REQ-03");
}

/// <summary>
/// Default <see cref="IRenameOperation"/> (module tagging-services). Holds the path lock of each source, moves with
/// ISafeFileOperations (conflicts -> " (n)", case-only renames, SRC-07) and publishes <see cref="FileEventKind.Moved"/> after every
/// successful move so projects, the index and open views follow the file (plan 03 "Pfadänderungen").
/// </summary>
public sealed class RenameOperation(ITaggingService tagging, IFileRenamer renamer, IComicArchiveFactory archives, ISafeFileOperations fileOperations, IPathLockProvider locks, IFileEventBus events) : IRenameOperation
{
    /// <summary>File events (Moved after each rename).</summary>
    public IFileEventBus Events { get; } = events;

    /// <summary>Tagging service (reads metadata).</summary>
    public ITaggingService Tagging { get; } = tagging;

    /// <summary>Renamer.</summary>
    public IFileRenamer Renamer { get; } = renamer;

    /// <summary>Archive factory (extension, writability).</summary>
    public IComicArchiveFactory Archives { get; } = archives;

    /// <summary>Atomic moves.</summary>
    public ISafeFileOperations FileOperations { get; } = fileOperations;

    /// <summary>Path locks.</summary>
    public IPathLockProvider Locks { get; } = locks;

    /// <inheritdoc />
    public BatchKind Kind => BatchKind.Rename;

    /// <inheritdoc />
    public Task<RenamePreview> PreviewAsync(IReadOnlyList<string> paths, RenameBatchOptions options, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-services: see docs/spec/09-gui-dialogs.md §10.3-§10.4, §10.6, GD-30..GD-33");

    /// <inheritdoc />
    public Task<BatchResult> RunAsync(IReadOnlyList<string> paths, RenameBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-services: see docs/spec/09-gui-dialogs.md §10.5-§10.6, docs/spec/07-renamer-cbl-cli-settings.md §6.10, CLI-2, CLI-3, SRC-07");
}

/// <summary>Default <see cref="IConvertOperation"/> (module tagging-services).</summary>
public sealed class ConvertOperation(IArchiveConverter converter) : IConvertOperation
{
    /// <summary>Converter.</summary>
    public IArchiveConverter Converter { get; } = converter;

    /// <inheritdoc />
    public BatchKind Kind => BatchKind.Convert;

    /// <inheritdoc />
    public Task<BatchResult> RunAsync(IReadOnlyList<string> paths, ConvertBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-services: see docs/spec/07-renamer-cbl-cli-settings.md §6.11, docs/spec/08-gui-main-window.md §1.15, docs/plans/01-7zip-integration.md, SRC-04");
}

/// <summary>Default <see cref="IRemoveTagsOperation"/> (module tagging-services).</summary>
public sealed class RemoveTagsOperation(ITaggingService tagging) : IRemoveTagsOperation
{
    /// <summary>Tagging service.</summary>
    public ITaggingService Tagging { get; } = tagging;

    /// <inheritdoc />
    public BatchKind Kind => BatchKind.RemoveTags;

    /// <inheritdoc />
    public Task<BatchResult> RunAsync(IReadOnlyList<string> paths, RemoveTagsBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-services: see docs/spec/07-renamer-cbl-cli-settings.md §6.7, docs/spec/08-gui-main-window.md §1.15");
}

/// <summary>Default <see cref="ICopyTagsOperation"/> (module tagging-services).</summary>
public sealed class CopyTagsOperation(ITaggingService tagging) : ICopyTagsOperation
{
    /// <summary>Tagging service.</summary>
    public ITaggingService Tagging { get; } = tagging;

    /// <inheritdoc />
    public BatchKind Kind => BatchKind.CopyTags;

    /// <inheritdoc />
    public Task<BatchResult> RunAsync(IReadOnlyList<string> paths, CopyTagsBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-services: see docs/spec/07-renamer-cbl-cli-settings.md §6.8, GM-18");
}

/// <summary>Default <see cref="IParseFilenamesOperation"/> (module tagging-services).</summary>
public sealed class ParseFilenamesOperation(ITaggingService tagging, IFilenameParser parser) : IParseFilenamesOperation
{
    /// <summary>Tagging service.</summary>
    public ITaggingService Tagging { get; } = tagging;

    /// <summary>Filename parser.</summary>
    public IFilenameParser Parser { get; } = parser;

    /// <inheritdoc />
    public BatchKind Kind => BatchKind.ParseFilenames;

    /// <inheritdoc />
    public Task<BatchResult> RunAsync(IReadOnlyList<string> paths, ParseFilenamesBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-services: see docs/spec/07-renamer-cbl-cli-settings.md §6.5, §6.9, §6.14");
}

/// <summary>Default <see cref="IApplyCblOperation"/> (module tagging-services).</summary>
public sealed class ApplyCblOperation(ITaggingService tagging) : IApplyCblOperation
{
    /// <summary>Tagging service.</summary>
    public ITaggingService Tagging { get; } = tagging;

    /// <inheritdoc />
    public BatchKind Kind => BatchKind.ApplyCbl;

    /// <inheritdoc />
    public Task<BatchResult> RunAsync(IReadOnlyList<string> paths, ApplyCblBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-services: see docs/spec/07-renamer-cbl-cli-settings.md §2.4");
}

/// <summary>Default <see cref="IApplyMatchesOperation"/> (module tagging-services).</summary>
public sealed class ApplyMatchesOperation(ITaggingService tagging) : IApplyMatchesOperation
{
    /// <summary>Tagging service.</summary>
    public ITaggingService Tagging { get; } = tagging;

    /// <inheritdoc />
    public BatchKind Kind => BatchKind.ApplyMatches;

    /// <inheritdoc />
    public Task<BatchResult> RunAsync(IReadOnlyList<string> paths, ApplyMatchesBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken) =>
        throw new NotImplementedException("tagging-services: see docs/spec/09-gui-dialogs.md §9, #815, GD-29");
}
