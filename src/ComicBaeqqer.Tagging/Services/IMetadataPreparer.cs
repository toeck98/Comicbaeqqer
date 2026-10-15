using System.Globalization;
using System.Reflection;
using ComicBaeqqer.Core.Cbl;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;
using ComicBaeqqer.Online.Sources;
using ComicBaeqqer.Tagging.Settings;

namespace ComicBaeqqer.Tagging.Services;

/// <summary>
/// Post-processing and merge of downloaded metadata (Python <c>md.prepare_metadata</c>, docs/spec/06-identification.md §5.1)
/// with the port fixes: CBL transform on import exactly once (C-1), HTML -> text only on the SOURCE description (T32,
/// KI-REQ-14), "clear existing" only for this step (#845), notes stamp
/// <c>"Tagged with ComicBaeqqer {version} using info from {source} on {yyyy-MM-dd HH:mm:ss}. [Issue ID {id}]"</c> merged with
/// the fixed CombineNotes keeping user text (SRC-18; marker "Tagged with " also recognises old "Tagged with ComicTagger" notes),
/// auto imprint via IPublisherRegistry, Count from the source only when ComicVineSettings.WriteIssueCount (SRC-21), user edits
/// last (KI-REQ-01). Pure apart from the clock (TimeProvider, local time, invariant format). Vectors:
/// identify-prepare-metadata.json, identify-combine-notes.json. Module tagging-services.
/// </summary>
public interface IMetadataPreparer
{
    /// <summary>Returns the merged metadata (new instance; inputs untouched).</summary>
    /// <param name="local">Local metadata (tags/filename).</param>
    /// <param name="online">Freshly fetched source metadata.</param>
    /// <param name="settings">Settings snapshot.</param>
    /// <param name="options">Per-call overrides (clear existing, auto imprint, user edits).</param>
    GenericMetadata Prepare(GenericMetadata local, GenericMetadata online, AppSettings settings, ApplyMatchOptions options);
}

/// <summary>Default <see cref="IMetadataPreparer"/> (module tagging-services).</summary>
public sealed class MetadataPreparer : IMetadataPreparer
{
    /// <summary>Marker that identifies the tool's note line.</summary>
    public const string NotesMarker = "Tagged with ";

    /// <summary>Creates the preparer.</summary>
    public MetadataPreparer(IPublisherRegistry publishers, IMetadataSourceRegistry sources, TimeProvider timeProvider)
    {
        Publishers = publishers;
        Sources = sources;
        TimeProvider = timeProvider;
    }

    /// <summary>Publisher registry (auto imprint).</summary>
    public IPublisherRegistry Publishers { get; }

    /// <summary>Sources (attribution names).</summary>
    public IMetadataSourceRegistry Sources { get; }

    /// <summary>Clock.</summary>
    public TimeProvider TimeProvider { get; }

    /// <summary>Tool version written into the notes stamp (default: assembly informational version without build metadata).</summary>
    public string Version { get; init; } = DefaultVersion();

    /// <inheritdoc />
    public GenericMetadata Prepare(GenericMetadata local, GenericMetadata online, AppSettings settings, ApplyMatchOptions options)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(online);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);
        var merge = settings.MetadataOptions;

        // 1. Prepare the online data on a copy: CBL transform exactly once (C-1), HTML -> text on the SOURCE description only (T32).
        var source = online.Clone();
        if (merge.ApplyTransformOnImport)
        {
            source = CblTransformer.Apply(source, merge.ToCblOptions());
        }

        var description = HtmlDescriptionCleaner.Cleanup(source.Description, merge.RemoveHtmlTables);
        source.Description = string.IsNullOrEmpty(description) ? null : description;
        if (!settings.Sources.ComicVine.WriteIssueCount && string.Equals(source.DataOrigin?.Id, "comicvine", StringComparison.Ordinal))
        {
            source.IssueCount = null; // SRC-21: Count only from the source when explicitly enabled
        }

        // 2. "Clear existing" applies only to this online step (#845); the caller's local metadata is never touched.
        var clear = options.ClearExisting ?? settings.AutoTag.ClearTags;
        var final = clear ? new GenericMetadata() : local.Clone();
        final.Overlay(source, merge.MetadataMerge, merge.MetadataMergeLists);

        // 3. Auto imprint, then the notes stamp (merged issue id / origin, as in md.py).
        if (options.AutoImprint ?? settings.AutoTag.AutoImprint)
        {
            final.FixPublisher(Publishers);
        }

        var issueId = string.IsNullOrEmpty(final.IssueId) ? "" : $" [Issue ID {final.IssueId}]";
        var origin = final.DataOrigin is null ? "" : $" using info from {final.DataOrigin.Name}";
        var now = TimeProvider.GetLocalNow().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var stamp = $"Tagged with ComicBaeqqer {Version}{origin} on {now}.{issueId}";
        final.Notes = TextUtil.CombineNotes(final.Notes, stamp, NotesMarker);

        // 4. Explicit user edits always win (KI-REQ-01).
        if (options.UserEdits is { IsEmpty: false } edits)
        {
            final = MetadataMerger.ApplyPatch(final, edits);
        }

        return final;
    }

    private static string DefaultVersion()
    {
        var info = typeof(MetadataPreparer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(info))
        {
            return "1.0.0";
        }

        var plus = info.IndexOf('+', StringComparison.Ordinal);
        return plus > 0 ? info[..plus] : info;
    }
}
