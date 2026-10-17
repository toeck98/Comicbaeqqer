using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Core.Tags;
using ComicBaeqqer.Online.Images;
using ComicBaeqqer.Online.Models;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Batch;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace ComicBaeqqer.Web.Services.Covers;

/// <summary>Replace the cover or add a new one in front of it (plan 07 7.9).</summary>
public enum CoverMode
{
    /// <summary>The new image takes the place of the cover.</summary>
    Replace,

    /// <summary>The new image becomes the front cover, the old cover moves back and keeps a page type.</summary>
    Add,
}

/// <summary>What happens to the old cover.</summary>
public enum OldCoverHandling
{
    /// <summary>Removed from the archive (kept in the trash of the change log).</summary>
    Remove,

    /// <summary>Kept as page type InnerCover.</summary>
    InnerCover,

    /// <summary>Kept as page type Story.</summary>
    Story,
}

/// <summary>One cover change of one archive.</summary>
public sealed record CoverApplyRequest
{
    /// <summary>Archive path.</summary>
    public required string Path { get; init; }

    /// <summary>Replace or add.</summary>
    public CoverMode Mode { get; init; } = CoverMode.Replace;

    /// <summary>Old cover handling for <see cref="CoverMode.Replace"/>; <see cref="CoverMode.Add"/> always keeps the old cover.</summary>
    public OldCoverHandling OldCover { get; init; } = OldCoverHandling.Remove;

    /// <summary>The new image (exactly one of <see cref="Image"/> and <see cref="SourcePage"/>).</summary>
    public PreparedCover? Image { get; init; }

    /// <summary>Archive index of another page of the same archive that becomes the cover.</summary>
    public int? SourcePage { get; init; }

    /// <summary>Convert a CBR/RAR first (the caller asked the user).</summary>
    public bool AllowConversion { get; init; }

    /// <summary>Conversion options (default: settings).</summary>
    public ArchiveConversionOptions? Conversion { get; init; }
}

/// <summary>The online covers of the issue a file is tagged with.</summary>
/// <param name="SourceId">Metadata source id.</param>
/// <param name="IssueId">Issue id (null if the file has none).</param>
/// <param name="Urls">Cover URL first, then the alternate covers.</param>
/// <param name="Problem">English reason when no cover could be found.</param>
public sealed record OnlineCoverInfo(string? SourceId, string? IssueId, IReadOnlyList<string> Urls, string? Problem)
{
    /// <summary>The main cover URL.</summary>
    public string? CoverUrl => Urls.Count > 0 ? Urls[0] : null;
}

/// <summary>One row of the bulk preview "Cover von Comic Vine einsetzen".</summary>
/// <param name="Path">Archive path.</param>
/// <param name="Online">The online covers (or the problem).</param>
public sealed record CoverPlanItem(string Path, OnlineCoverInfo Online)
{
    /// <summary>True if there is a cover to download.</summary>
    public bool CanApply => Online.CoverUrl is not null;
}

/// <summary>Options of the bulk cover replacement.</summary>
public sealed record CoverBatchOptions
{
    /// <summary>Old cover handling (<see cref="CoverMode.Replace"/>).</summary>
    public OldCoverHandling OldCover { get; init; } = OldCoverHandling.Remove;

    /// <summary>Image preparation; null = from the settings.</summary>
    public CoverImageOptions? Image { get; init; }

    /// <summary>Convert CBR/RAR archives first.</summary>
    public bool AllowConversion { get; init; }

    /// <summary>Conversion options.</summary>
    public ArchiveConversionOptions? Conversion { get; init; }
}

/// <summary>
/// Cover replacement over the page operations (plan 07 7.9): sources are an uploaded image, a cover of the matched online issue
/// (always fetched through <see cref="IImageCache"/>) and another page of the archive. Everything runs through
/// <see cref="IPageOperationService"/> (logged, atomic, removed covers go to the trash); page types are corrected in a second
/// logged tag write (<see cref="ChangeAction.ReplaceCover"/>).
/// </summary>
public interface ICoverReplaceService
{
    /// <summary>Archive index of the current front cover (0 if unknown).</summary>
    Task<int> FindCoverIndexAsync(string path, CancellationToken cancellationToken);

    /// <summary>Applies one cover change.</summary>
    Task<FileResult> ApplyAsync(CoverApplyRequest request, CancellationToken cancellationToken);

    /// <summary>Looks up the cover URLs of the issue the file is tagged with (or <paramref name="known"/> if given).</summary>
    Task<OnlineCoverInfo> FindOnlineCoversAsync(string path, GenericMetadata? known, bool refresh, CancellationToken cancellationToken);

    /// <summary>Downloads a cover through the image cache and validates it.</summary>
    Task<CoverPrepareResult> FetchCoverAsync(string url, CoverImageOptions options, CancellationToken cancellationToken);

    /// <summary>Builds the list preview of the bulk action.</summary>
    Task<IReadOnlyList<CoverPlanItem>> PlanOnlineAsync(IReadOnlyList<string> paths, IProgress<BatchProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Replaces the covers of the planned files with the online covers.</summary>
    Task<BatchResult> ApplyOnlineAsync(IReadOnlyList<CoverPlanItem> items, CoverBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken);

    /// <summary>After an auto-tag: sets the online cover of every successfully tagged file; returns the number of files that could not be changed.</summary>
    Task<(BatchResult Result, int Problems)> ApplyAfterTaggingAsync(BatchResult tagged, CoverBatchOptions options, CancellationToken cancellationToken);
}

/// <summary>Default <see cref="ICoverReplaceService"/>.</summary>
public sealed class CoverReplaceService(
    IComicArchiveFactory archives,
    IPageOperationService pageOperations,
    IChangeLog? log,
    IImageCache images,
    IMetadataSourceRegistry sources,
    IMetadataFormatRegistry formats,
    IArchiveConverter converter,
    ISettingsStore settings) : ICoverReplaceService
{
    /// <summary>Creates the service from DI (it is not registered in the frozen DI file, like <c>HistoryRestoreService</c>).</summary>
    public static CoverReplaceService Create(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new CoverReplaceService(
            services.GetRequiredService<IComicArchiveFactory>(),
            services.GetRequiredService<IPageOperationService>(),
            services.GetService<IChangeLog>(),
            services.GetRequiredService<IImageCache>(),
            services.GetRequiredService<IMetadataSourceRegistry>(),
            services.GetRequiredService<IMetadataFormatRegistry>(),
            services.GetRequiredService<IArchiveConverter>(),
            services.GetRequiredService<ISettingsStore>());
    }

    private sealed record State(int PageCount, int CoverIndex, string OldType, IReadOnlyList<string> PageNames);

    /// <inheritdoc />
    public async Task<int> FindCoverIndexAsync(string path, CancellationToken cancellationToken) =>
        (await ReadStateAsync(path, cancellationToken).ConfigureAwait(false)).CoverIndex;

    private async Task<State> ReadStateAsync(string path, CancellationToken cancellationToken)
    {
        using var archive = archives.Open(path);
        var names = archive.GetPageNames();
        var cover = -1;
        var type = "";
        foreach (var id in archive.GetPresentFormats())
        {
            var read = await archive.ReadTagsAsync(id, cancellationToken).ConfigureAwait(false);
            if (!read.Success)
            {
                continue;
            }

            var md = read.Metadata;
            md.ApplyDefaultPageList(names);
            var index = md.GetCoverPageIndexList().FirstOrDefault(-1);
            if (index >= 0 && index < names.Count)
            {
                cover = index;
                type = md.Pages.FirstOrDefault(p => p.ArchiveIndex == index)?.Type ?? "";
                break;
            }
        }

        return new State(names.Count, cover < 0 ? 0 : cover, type, names);
    }

    /// <inheritdoc />
    public async Task<FileResult> ApplyAsync(CoverApplyRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var path = request.Path;
        if (string.IsNullOrEmpty(path))
        {
            throw new ArgumentException("The path is empty.", nameof(request));
        }

        if ((request.Image is null) == (request.SourcePage is null))
        {
            return Rejected(path, "Exactly one cover source (image or archive page) must be given.");
        }

        try
        {
            var converted = await ConvertIfNeededAsync(request, cancellationToken).ConfigureAwait(false);
            if (converted.Failure is not null)
            {
                return converted.Failure;
            }

            var target = converted.Path;
            var result = await ApplyCoreAsync(request, target, cancellationToken).ConfigureAwait(false);
            return target == path || result.NewPath is not null ? result : result with { NewPath = target };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ComicBaeqqerException or IOException or UnauthorizedAccessException)
        {
            return FileResult.Fail(path, OperationStatus.WriteFailed, $"Changing the cover of '{path}' failed: {ex.Message}");
        }
    }

    private async Task<(string Path, FileResult? Failure)> ConvertIfNeededAsync(CoverApplyRequest request, CancellationToken cancellationToken)
    {
        ArchiveCapabilities caps;
        try
        {
            using var archive = archives.Open(request.Path);
            caps = archive.GetCapabilities();
        }
        catch (Exception ex) when (ex is ComicBaeqqerException or IOException or UnauthorizedAccessException)
        {
            return (request.Path, FileResult.Fail(request.Path, OperationStatus.ReadFailed, $"Cannot open '{request.Path}': {ex.Message}"));
        }

        if (!caps.NeedsConversionToWrite)
        {
            return (request.Path, null);
        }

        if (!request.AllowConversion)
        {
            return (request.Path, new FileResult(request.Path, OperationStatus.Unsupported, $"'{request.Path}' must be converted before the cover can be changed.") { Detail = "needs-conversion" });
        }

        var options = request.Conversion ?? new ArchiveConversionOptions
        {
            TargetFormat = settings.Current.Archives.ConversionTargetFormat,
            DeleteOriginal = settings.Current.Archives.DeleteOriginalAfterConversion,
        };
        var conversion = await converter.ConvertAsync(request.Path, options, cancellationToken).ConfigureAwait(false);
        return conversion.Status == OperationStatus.Success && !string.IsNullOrEmpty(conversion.NewPath)
            ? (conversion.NewPath, null)
            : (request.Path, FileResult.Fail(request.Path, conversion.Status == OperationStatus.Success ? OperationStatus.WriteFailed : conversion.Status, conversion.Message ?? $"Converting '{request.Path}' failed."));
    }

    private async Task<FileResult> ApplyCoreAsync(CoverApplyRequest request, string path, CancellationToken cancellationToken)
    {
        var state = await ReadStateAsync(path, cancellationToken).ConfigureAwait(false);
        if (state.PageCount == 0)
        {
            return Rejected(path, $"'{path}' has no pages.");
        }

        var c = state.CoverIndex;
        var keep = request.Mode == CoverMode.Add || request.OldCover != OldCoverHandling.Remove;
        var oldType = request.Mode == CoverMode.Add ? OldTypeForAdd(state.OldType) : request.OldCover == OldCoverHandling.InnerCover ? PageType.InnerCover : PageType.Story;
        FileResult result;

        if (request.Image is { } image)
        {
            if (!keep)
            {
                result = await pageOperations.ReplacePageAsync(path, c, image.Data, image.FileName, cancellationToken).ConfigureAwait(false);
                return Describe(result, "Cover replaced");
            }

            result = await pageOperations.AddPageAsync(path, image.Data, image.FileName, c, cancellationToken).ConfigureAwait(false);
            return result.Status == OperationStatus.Success
                ? await FixTypesAsync(result, path, c, c + 1, oldType, "Cover added", cancellationToken).ConfigureAwait(false)
                : result;
        }

        var p = request.SourcePage!.Value;
        if (p < 0 || p >= state.PageCount)
        {
            return Rejected(path, $"page {p} does not exist (the archive has {state.PageCount} pages)");
        }

        if (p == c)
        {
            return Rejected(path, "the chosen page already is the cover");
        }

        if (!keep)
        {
            var minimum = Math.Max(1, settings.Current.History.MinPagesAfterPageEdit);
            if (state.PageCount - 1 < minimum)
            {
                return Rejected(path, $"only {state.PageCount - 1} pages would be left, the minimum is {minimum}");
            }

            byte[] data;
            using (var archive = archives.Open(path))
            {
                var read = await archive.ReadPageAsync(p, cancellationToken).ConfigureAwait(false);
                if (!read.Success)
                {
                    return FileResult.Fail(path, OperationStatus.ReadFailed, $"Cannot read page {p} of '{path}': {read.Error}");
                }

                data = read.Data!;
            }

            var pageName = state.PageNames[p].Replace('\\', '/');
            result = await pageOperations.ReplacePageAsync(path, c, data, pageName[(pageName.LastIndexOf('/') + 1)..], cancellationToken).ConfigureAwait(false);
            if (result.Status != OperationStatus.Success)
            {
                return result;
            }

            var removed = await pageOperations.RemovePagesAsync(path, [p], cancellationToken).ConfigureAwait(false);
            return removed.Status == OperationStatus.Success
                ? Describe(removed, "Page used as cover, old cover removed")
                : FileResult.Fail(path, removed.Status, $"The cover was replaced but the original page could not be removed: {removed.Message}");
        }

        result = await pageOperations.MovePageAsync(path, p, c, cancellationToken).ConfigureAwait(false);
        return result.Status == OperationStatus.Success
            ? await FixTypesAsync(result, path, c, p > c ? c + 1 : c - 1, oldType, "Page used as cover", cancellationToken).ConfigureAwait(false)
            : result;
    }

    // The old cover of "add" keeps its type unless it was the front cover (then it becomes a story page).
    private static string OldTypeForAdd(string type) =>
        string.IsNullOrEmpty(type) || string.Equals(type, PageType.FrontCover, StringComparison.OrdinalIgnoreCase) ? PageType.Story : type;

    private static FileResult Describe(FileResult result, string message) => result with { Message = message + " (" + System.IO.Path.GetFileName(result.Path) + ")" };

    private static FileResult Rejected(string path, string reason) =>
        new(path, OperationStatus.Skipped, $"The cover of '{path}' was not changed: {reason}.") { Detail = "rejected" };

    // Sets FrontCover on the new page and the kept type on the old cover in every tag format that stores a page list.
    private async Task<FileResult> FixTypesAsync(FileResult pageResult, string path, int newIndex, int oldIndex, string oldType, string message, CancellationToken cancellationToken)
    {
        List<(string Id, GenericMetadata Metadata)> edits = [];
        using (var archive = archives.Open(path))
        {
            var names = archive.GetPageNames();
            foreach (var id in archive.GetPresentFormats())
            {
                if (formats.Find(id) is not { } format || !format.SupportedFields.Contains(MetadataField.Pages))
                {
                    continue;
                }

                var read = await archive.ReadTagsAsync(id, cancellationToken).ConfigureAwait(false);
                if (!read.Success)
                {
                    continue;
                }

                var md = read.Metadata.Clone();
                md.ApplyDefaultPageList(names);
                foreach (var page in md.Pages)
                {
                    if (page.ArchiveIndex == newIndex)
                    {
                        page.Type = PageType.FrontCover;
                    }
                    else if (page.ArchiveIndex == oldIndex)
                    {
                        page.Type = oldType;
                    }
                    else if (string.Equals(page.Type, PageType.FrontCover, StringComparison.OrdinalIgnoreCase))
                    {
                        page.Type = PageType.Story; // never two front covers
                    }
                }

                edits.Add((id, md));
            }
        }

        if (edits.Count == 0)
        {
            return Describe(pageResult, message);
        }

        var ids = edits.Select(e => e.Id).ToList();
        var write = await log.RecordTagWriteAsync(archives, path, ChangeAction.ReplaceCover, ids, async () =>
        {
            FileResult last = FileResult.Ok(path);
            using var archive = archives.Open(path);
            foreach (var (id, md) in edits)
            {
                last = await archive.WriteTagsAsync(md, [id], new WriteTagsOptions { ApplyArchiveInfo = false }, cancellationToken).ConfigureAwait(false);
                if (last.Status != OperationStatus.Success)
                {
                    break;
                }
            }

            return last;
        }, cancellationToken).ConfigureAwait(false);
        return write.Status == OperationStatus.Success
            ? Describe(pageResult, message)
            : FileResult.Fail(path, write.Status, $"The cover was changed but the page types could not be updated: {write.Message}");
    }

    /// <inheritdoc />
    public async Task<OnlineCoverInfo> FindOnlineCoversAsync(string path, GenericMetadata? known, bool refresh, CancellationToken cancellationToken)
    {
        var candidates = new List<GenericMetadata>();
        if (known is not null)
        {
            candidates.Add(known);
        }

        try
        {
            using var archive = archives.Open(path);
            foreach (var id in archive.GetPresentFormats())
            {
                var read = await archive.ReadTagsAsync(id, cancellationToken).ConfigureAwait(false);
                if (read.Success)
                {
                    candidates.Add(read.Metadata);
                }
            }
        }
        catch (Exception ex) when (ex is ComicBaeqqerException or IOException or UnauthorizedAccessException)
        {
            return new OnlineCoverInfo(null, null, [], $"Cannot read the tags of '{path}': {ex.Message}");
        }

        var sourceId = candidates.Select(m => m.DataOrigin?.Id).FirstOrDefault(i => !string.IsNullOrEmpty(i)) ?? settings.Current.Sources.Source;
        var source = sources.Find(sourceId);
        if (source is null)
        {
            return new OnlineCoverInfo(sourceId, null, [], $"Metadata source '{sourceId}' is not available.");
        }

        var issueId = candidates.Select(m => m.IssueId).FirstOrDefault(i => !string.IsNullOrWhiteSpace(i))
            ?? candidates.Select(source.FindIssueId).FirstOrDefault(i => !string.IsNullOrWhiteSpace(i));
        if (string.IsNullOrWhiteSpace(issueId))
        {
            return new OnlineCoverInfo(sourceId, null, [], "The file has no stored issue id (tag it online first).");
        }

        // The edited metadata may already carry the cover URLs (after "Online suchen"); no request needed then.
        var urls = known is null ? [] : CoverUrls(known);
        if (urls.Count > 0 && string.Equals(known!.IssueId, issueId, StringComparison.Ordinal))
        {
            return new OnlineCoverInfo(sourceId, issueId, urls, null);
        }

        try
        {
            var issue = await source.FetchIssueAsync(issueId, new MetadataRequestOptions { RefreshCache = refresh }, cancellationToken).ConfigureAwait(false);
            if (issue is null)
            {
                return new OnlineCoverInfo(sourceId, issueId, [], $"Issue {issueId} was not found at the source.");
            }

            urls = CoverUrls(issue);
            return new OnlineCoverInfo(sourceId, issueId, urls, urls.Count == 0 ? $"Issue {issueId} has no cover." : null);
        }
        catch (MetadataSourceException ex)
        {
            return new OnlineCoverInfo(sourceId, issueId, [], $"Cannot load issue {issueId}: {ex.Message}");
        }
    }

    private static List<string> CoverUrls(GenericMetadata metadata)
    {
        var urls = new List<string>();
        if (metadata.CoverImage is { Url.Length: > 0 } cover)
        {
            urls.Add(cover.Url);
        }

        foreach (var alternate in metadata.AlternateImages)
        {
            if (!string.IsNullOrWhiteSpace(alternate.Url) && !urls.Contains(alternate.Url, StringComparer.Ordinal))
            {
                urls.Add(alternate.Url);
            }
        }

        return urls;
    }

    /// <inheritdoc />
    public async Task<CoverPrepareResult> FetchCoverAsync(string url, CoverImageOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var fetched = await images.GetAsync(url, cancellationToken).ConfigureAwait(false);
        return fetched.Data is null
            ? new CoverPrepareResult(null, $"The cover could not be downloaded ({fetched.Failure}): {fetched.Message}")
            : CoverImageProcessor.Prepare(fetched.Data, options);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CoverPlanItem>> PlanOnlineAsync(IReadOnlyList<string> paths, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var items = new List<CoverPlanItem>(paths.Count);
        for (var i = 0; i < paths.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new BatchProgress { Index = i + 1, Total = paths.Count, CurrentPath = paths[i] });
            items.Add(new CoverPlanItem(paths[i], await FindOnlineCoversAsync(paths[i], null, false, cancellationToken).ConfigureAwait(false)));
        }

        return items;
    }

    /// <inheritdoc />
    public async Task<BatchResult> ApplyOnlineAsync(IReadOnlyList<CoverPlanItem> items, CoverBatchOptions options, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(options);
        var started = DateTimeOffset.UtcNow;
        var imageOptions = options.Image ?? CoverImageOptions.FromSettings(settings.Current);
        var results = new List<FileResult>(items.Count);
        var cancelled = false;
        using var job = ComicBaeqqer.Core.Diagnostics.JobScope.Start("replacecovers", items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (cancellationToken.IsCancellationRequested)
            {
                results.Add(FileResult.Fail(item.Path, OperationStatus.Cancelled, "Cancelled"));
                job.RecordFile(item.Path, i + 1, OperationStatus.Cancelled);
                cancelled = true;
                continue;
            }

            progress?.Report(new BatchProgress { Index = i + 1, Total = items.Count, CurrentPath = item.Path });
            FileResult result;
            using var fileScope = job.StartFile(item.Path, i + 1);
            try
            {
                result = await ApplyOneOnlineAsync(item, options, imageOptions, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                result = FileResult.Fail(item.Path, OperationStatus.Cancelled, "Cancelled");
                cancelled = true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result = FileResult.Fail(item.Path, OperationStatus.WriteFailed, $"Changing the cover of '{item.Path}' failed: {ex.Message}");
            }

            fileScope.Complete(result.Status);
            results.Add(result);
            progress?.Report(new BatchProgress { Index = i + 1, Total = items.Count, CurrentPath = item.Path, Completed = result });
        }

        var coverOutcome = cancelled ? BatchOutcome.Cancelled : results.Any(r => r.Status.IsFailure()) ? BatchOutcome.CompletedWithErrors : BatchOutcome.Succeeded;
        job.Finish(coverOutcome.ToString());
        return new BatchResult
        {
            Kind = BatchKind.ReplaceCovers,
            Files = results,
            Outcome = coverOutcome,
            StartedUtc = started,
            FinishedUtc = DateTimeOffset.UtcNow,
        };
    }

    private async Task<FileResult> ApplyOneOnlineAsync(CoverPlanItem item, CoverBatchOptions options, CoverImageOptions imageOptions, CancellationToken cancellationToken)
    {
        if (item.Online.CoverUrl is not { } url)
        {
            return new FileResult(item.Path, OperationStatus.Skipped, $"'{item.Path}': {item.Online.Problem ?? "no online cover available"}.") { Detail = "no-cover" };
        }

        var cover = await FetchCoverAsync(url, imageOptions, cancellationToken).ConfigureAwait(false);
        if (cover.Cover is null)
        {
            return FileResult.Fail(item.Path, OperationStatus.FetchFailed, $"'{item.Path}': {cover.Error}");
        }

        return await ApplyAsync(new CoverApplyRequest
        {
            Path = item.Path,
            Mode = CoverMode.Replace,
            OldCover = options.OldCover,
            Image = cover.Cover,
            AllowConversion = options.AllowConversion,
            Conversion = options.Conversion,
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<(BatchResult Result, int Problems)> ApplyAfterTaggingAsync(BatchResult tagged, CoverBatchOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tagged);
        var files = new List<FileResult>(tagged.Files.Count);
        var problems = 0;
        foreach (var file in tagged.Files)
        {
            if (file.Status != OperationStatus.Success)
            {
                files.Add(file);
                continue;
            }

            var path = string.IsNullOrEmpty(file.NewPath) ? file.Path : file.NewPath;
            try
            {
                var plan = new CoverPlanItem(path, await FindOnlineCoversAsync(path, null, false, cancellationToken).ConfigureAwait(false));
                var batch = await ApplyOnlineAsync([plan], options, null, cancellationToken).ConfigureAwait(false);
                var one = batch.Files[0];
                if (one.Status == OperationStatus.Success)
                {
                    files.Add(file with { Warnings = [.. file.Warnings, one.Message ?? "Cover replaced"] });
                }
                else
                {
                    problems++;
                    files.Add(file with { Warnings = [.. file.Warnings, "Cover not changed: " + (one.Message ?? one.Status.ToString())] });
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                problems++;
                files.Add(file with { Warnings = [.. file.Warnings, "Cover not changed: " + ex.Message] });
            }
        }

        return (new BatchResult
        {
            Kind = tagged.Kind,
            Files = files,
            Outcome = tagged.Outcome,
            StartedUtc = tagged.StartedUtc,
            FinishedUtc = DateTimeOffset.UtcNow,
            Message = tagged.Message,
        }, problems);
    }
}
