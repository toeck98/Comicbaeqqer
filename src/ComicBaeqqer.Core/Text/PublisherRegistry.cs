using ComicBaeqqer.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Core.Text;

/// <summary>
/// Publisher / imprint normalisation (Python <c>ImprintDict</c>, <c>publishers</c>, <c>get_publisher</c>,
/// <c>update_publishers</c>; docs/spec/02-utils-issuestring-publishers.md §1.26, §2). Seeded from the embedded
/// <c>Text/Resources/publishers.json</c> (verbatim copy), then merged with the optional admin file
/// <see cref="IAppPaths.PublishersOverrideFile"/>. Alias keys are case-folded on insertion (fixes U-20, revives the 5 dead
/// entries); top-level names are matched case-insensitively in <see cref="Update"/>. Updates swap an immutable snapshot
/// atomically (thread-safe for concurrent circuits). Vectors: utils-publishers.json. Module core-metadata.
/// </summary>
public interface IPublisherRegistry
{
    /// <summary>Canonical publisher names in priority (insertion) order.</summary>
    IReadOnlyList<string> PublisherNames { get; }

    /// <summary>
    /// Looks <paramref name="publisher"/> up: alias of publisher P -> (canonical imprint or "", P); P's own name (case-insensitive) -> ("", P);
    /// unknown -> ("", input unchanged). Never throws.
    /// </summary>
    (string Imprint, string Publisher) GetPublisher(string publisher);

    /// <summary>Merges <c>{ publisher: { alias: imprint } }</c> data (existing publishers extended, new ones appended).</summary>
    void Update(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> data);

    /// <summary>Case-folded single-word publisher names for the filename lexer keyword table (spec 04 §1.4, spec 07 §6.1).</summary>
    IReadOnlySet<string> SingleWordPublisherKeywords { get; }

    /// <summary>Raised after <see cref="Update"/> (the filename parser rebuilds its keyword table).</summary>
    event EventHandler? Changed;
}

