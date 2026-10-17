using System.Globalization;
using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.Diagnostics;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Results;
using ComicBaeqqer.Online.Images;
using ComicBaeqqer.Online.Models;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Tagging.Identification;

/// <summary>Synchronous <see cref="IProgress{T}"/> (Progress&lt;T&gt; posts to a synchronisation context).</summary>
internal sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}

/// <summary>A decoded local page variant.</summary>
internal sealed record LocalImage(string Name, DecodedImage Image);

/// <summary>Local cover variants of one run plus lazily loaded extra pages (round 2) and their hashes per kind.</summary>
internal sealed class LocalImageSet(IReadOnlyList<LocalImage> covers, Func<CancellationToken, Task<IReadOnlyList<LocalImage>>> loadExtras)
{
    private readonly Dictionary<(bool Extended, HashKind Kind), IReadOnlyList<LocalImageHash>> _hashes = [];
    private IReadOnlyList<LocalImage>? _extras;

    /// <summary>Cover variants (cover(s), double page, border cropped).</summary>
    public IReadOnlyList<LocalImage> Covers { get; } = covers;

    public async Task<IReadOnlyList<LocalImageHash>> HashesAsync(IImageHasher hasher, bool extended, HashKind kind, Action<string> log, CancellationToken ct)
    {
        if (_hashes.TryGetValue((extended, kind), out var cached))
        {
            return cached;
        }

        var images = new List<LocalImage>(Covers);
        if (extended)
        {
            _extras ??= await loadExtras(ct).ConfigureAwait(false);
            images.AddRange(_extras);
        }

        var list = new List<LocalImageHash>();
        foreach (var img in images)
        {
            try
            {
                list.Add(new LocalImageHash(img.Name, hasher.ComputeHash(img.Image, kind)));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log($"Failed to hash local image '{img.Name}': {ex.Message}");
            }
        }

        _hashes[(extended, kind)] = list;
        return list;
    }
}

public sealed partial class IssueIdentifier
{
    /// <summary>State of ONE identification run (the identifier itself is stateless, ID-B6).</summary>
    private sealed class Run(IssueIdentifier owner, IComicArchive archive, IdentifierOptions options, IProgress<IdentifyProgress>? progress, IProgress<RateLimitWait>? rateLimitProgress)
    {
        private readonly List<string> _log = [];
        private int _current;
        private int _total;

        public IComicArchive Archive { get; } = archive;

        public IdentifierOptions Options { get; } = options;

        public IProgress<RateLimitWait>? RateLimitProgress { get; } = rateLimitProgress;

        public void Log(string line)
        {
            _log.Add(line);
            owner._logger.LogInformation("{Line}", line);
            progress?.Report(new IdentifyProgress(_current, _total, null, line));
        }

        public void Report(int current, int total, string? coverUrl)
        {
            _current = current;
            _total = total;
            progress?.Report(new IdentifyProgress(current, total, coverUrl, null));
        }

        public IdentificationResult Result(IdentificationOutcome outcome, OperationStatus status, IReadOnlyList<IssueResult> candidates, string? message = null, IdentificationDetail? detail = null) => new()
        {
            Outcome = outcome,
            Status = status,
            Candidates = candidates,
            Message = message,
            Detail = detail,
            Log = [.. _log],
        };

        public IdentificationResult Failed(MetadataSourceException ex)
        {
            Log($"Error: {ex.Message}");
            var status = ex.Kind == MetadataSourceErrorKind.RateLimit ? OperationStatus.RateLimited : OperationStatus.FetchFailed;
            return Result(IdentificationOutcome.Failed, status, [], ex.Message);
        }

        public void PrintTerms(string sourceName, SearchKeys terms, LocalImageSet covers)
        {
            var inv = CultureInfo.InvariantCulture;
            var text = $"Using {sourceName} to search for:\n\tSeries: {terms.Series}\n\tIssue:  {terms.IssueNumber}";
            if (terms.Month is { } m)
            {
                text += $"\n\tMonth:  {m.ToString(inv)}";
            }

            if (terms.Year is { } y)
            {
                text += $"\n\tYear:   {y.ToString(inv)}";
            }

            if (terms.IssueCount is { } c)
            {
                text += $"\n\tCount:  {c.ToString(inv)}";
            }

            Log(text);
            foreach (var img in covers.Covers)
            {
                Log($"Cover: {img.Name}");
            }

            Log($"Searching for {terms.Series} #{terms.IssueNumber} ...");
        }

        /// <summary>Collects the local cover variants (spec 06 §3.6); undecodable pages are skipped (ID-B1, ID-B5).</summary>
        public async Task<LocalImageSet> LoadCoversAsync(GenericMetadata md, CancellationToken ct)
        {
            var covers = new List<LocalImage>();
            foreach (var index in md.GetCoverPageIndexList())
            {
                covers.AddRange(await LoadPageAsync(index.ToString(CultureInfo.InvariantCulture), index, ct).ConfigureAwait(false));
            }

            return new LocalImageSet(covers, async token =>
            {
                var extras = new List<LocalImage>();
                for (var i = 1; i < Math.Min(3, Archive.PageCount); i++)
                {
                    // ID-B11: without a page list the archive index is the logical index.
                    var archiveIndex = md.Pages.Count == 0 ? i : md.GetArchivePageIndex(i);
                    extras.AddRange(await LoadPageAsync(i.ToString(CultureInfo.InvariantCulture), archiveIndex, token).ConfigureAwait(false));
                }

                return extras;
            });
        }

        private async Task<List<LocalImage>> LoadPageAsync(string name, int archiveIndex, CancellationToken ct)
        {
            var result = new List<LocalImage>();
            PageReadResult page;
            try
            {
                page = await Archive.ReadPageAsync(archiveIndex, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log($"Failed to read page {archiveIndex}: {ex.Message}");
                return result;
            }

            if (page.Data is not { Length: > 0 } data)
            {
                Log($"Failed to read page {archiveIndex}: {page.Error ?? "empty page"}");
                return result;
            }

            try
            {
                var image = owner.Hasher.Decode(data);
                if (image is null || image.Width <= 0 || image.Height <= 0)
                {
                    Log($"Failed to read image of page {archiveIndex}: not a decodable image");
                    return result;
                }

                result.Add(new LocalImage(name, image));
                if ((double)image.Height / image.Width < 1.0)
                {
                    result.Add(new LocalImage("double page", CoverCropping.CropDoublePage(image)));
                }

                if (CoverCropping.CropBorder(image, Options.BorderCropPercent) is { } cropped)
                {
                    result.Add(new LocalImage("black border cropped", cropped));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log($"Failed to process image of page {archiveIndex}: {ex.Message}");
            }

            return result;
        }

        /// <summary>
        /// Two round cover matching of spec 06 §3.9. <paramref name="keepFailedCandidates"/> keeps a candidate whose scoring
        /// threw with the "no match" score (volume path) instead of dropping it (classic path, KI-REQ-03).
        /// </summary>
        public async Task<CoverRounds> MatchAsync(
            IReadOnlyList<(ComicSeries Series, GenericMetadata Issue)> issues,
            LocalImageSet covers,
            bool keepFailedCandidates,
            CancellationToken ct)
        {
            using var span = ComicTelemetry.Start("identify cover compare");
            span?.SetTag("compare.candidates", issues.Count);
            var defaultKind = HashKind.AHash;
            foreach (var (_, issue) in issues)
            {
                if (KindOf(issue.CoverImage) is { } k)
                {
                    defaultKind = k;
                    break;
                }
            }

            return await IdentifySupport.RunRoundsAsync(
                alternates => MatchCoversAsync(issues, covers, alternates, defaultKind, keepFailedCandidates, ct),
                Options,
                Log).ConfigureAwait(false);
        }

        private async Task<List<IssueResult>> MatchCoversAsync(
            IReadOnlyList<(ComicSeries Series, GenericMetadata Issue)> issues,
            LocalImageSet covers,
            bool useAlternates,
            HashKind defaultKind,
            bool keepFailed,
            CancellationToken ct)
        {
            var results = new List<IssueResult>();
            var label = useAlternates ? " Alternate" : "";
            var counter = 0;
            foreach (var (series, issue) in issues)
            {
                ct.ThrowIfCancellationRequested();
                Report(counter, issues.Count, null);
                counter++;
                Log($"Examining{label} covers for Series ID: {series.Id} {series.Name} ({series.StartYear?.ToString(CultureInfo.InvariantCulture) ?? "None"}):");
                Score score;
                try
                {
                    score = await ScoreAsync(issue, covers, useAlternates, defaultKind, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // SRC-27 / ID-B3: one failing candidate must not discard the others.
                    owner._logger.LogWarning(ex, "Scoring{Label} covers of series {Series} failed", label, series.Id);
                    Log($"Scoring{label} covers of series {series.Name} failed: {ex.Message}");
                    if (!keepFailed)
                    {
                        continue;
                    }

                    score = CoverMatchScorer.NoMatch;
                }

                var match = new IssueResult(score, series, issue);
                results.Add(match);
                Log($"best score {match.Distance:000}");
                Log("");
            }

            return results;
        }

        private static HashKind? KindOf(ImageHash? hash) => hash?.Kind switch
        {
            "phash" => HashKind.PHash,
            "ahash" => HashKind.AHash,
            "dhash" => HashKind.DHash,
            _ => null,
        };

        private async Task<Score> ScoreAsync(GenericMetadata issue, LocalImageSet covers, bool useAlternates, HashKind defaultKind, CancellationToken ct)
        {
            // ID-B6: the local hash kind follows the candidate's hash, never instance state.
            var kind = KindOf(issue.CoverImage) ?? defaultKind;
            var alternates = useAlternates
                ? issue.AlternateImages.Where(a => KindOf(a) is not { } ak || ak == kind).ToList()
                : [];
            var local = await covers.HashesAsync(owner.Hasher, useAlternates, kind, Log, ct).ConfigureAwait(false);
            return await CoverMatchScorer.GetScoreAsync(issue.CoverImage, alternates, local, (urls, token) => ResolveAsync(urls, kind, token), ct).ConfigureAwait(false);
        }

        /// <summary>Downloads and hashes remote covers; a failing URL is skipped, never aborting the candidate (ID-B2).</summary>
        private async Task<IReadOnlyList<RemoteImageHash>> ResolveAsync(IReadOnlyList<string> urls, HashKind kind, CancellationToken ct)
        {
            var list = new List<RemoteImageHash>();
            foreach (var url in urls)
            {
                ct.ThrowIfCancellationRequested();
                ImageFetchResult fetched;
                try
                {
                    fetched = await owner.Images.GetAsync(url, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log($"Could not fetch cover image {url}: {ex.Message}");
                    continue;
                }

                if (fetched.Data is not { Length: > 0 } data)
                {
                    Log($"Skipping cover image {url}: {fetched.Failure?.ToString() ?? "no data"} {fetched.Message}".TrimEnd());
                    continue;
                }

                Report(_current, _total, url);
                ulong? hash = null;
                try
                {
                    hash = owner.Hasher.ComputeHashes(data)?.Get(kind);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log($"Could not hash cover image {url}: {ex.Message}");
                }

                if (hash is { } h)
                {
                    list.Add(new RemoteImageHash(url, h));
                }
                else
                {
                    Log($"Skipping cover image {url}: not a decodable image");
                }
            }

            return list;
        }
    }
}
