using Comicbaecker.Core.Metadata;
using Comicbaecker.Core.Text;
using Comicbaecker.Online.Sources;
using Comicbaecker.Tagging.Settings;

namespace Comicbaecker.Tagging.Services;

/// <summary>
/// Post-processing and merge of downloaded metadata (Python <c>md.prepare_metadata</c>, docs/spec/06-identification.md §5.1)
/// with the port fixes: CBL transform on import exactly once (C-1), HTML -> text only on the SOURCE description (T32,
/// KI-REQ-14), "clear existing" only for this step (#845), notes stamp
/// <c>"Tagged with Comicbaecker {version} using info from {source} on {yyyy-MM-dd HH:mm:ss}. [Issue ID {id}]"</c> merged with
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

    /// <inheritdoc />
    public GenericMetadata Prepare(GenericMetadata local, GenericMetadata online, AppSettings settings, ApplyMatchOptions options) =>
        throw new NotImplementedException("tagging-services: see docs/spec/06-identification.md §5.1, KI-REQ-01, SRC-18, C-1, T32");
}
