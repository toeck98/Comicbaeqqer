using Comicbaecker.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace Comicbaecker.Core.Text;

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

/// <summary>Default <see cref="IPublisherRegistry"/> (module core-metadata).</summary>
public sealed class PublisherRegistry : IPublisherRegistry
{
    /// <summary>Embedded resource name of the bundled publishers.json.</summary>
    public const string EmbeddedResourceName = "Comicbaecker.Core.Text.Resources.publishers.json";

    private readonly ILogger<PublisherRegistry> _logger;

    /// <summary>
    /// Creates the registry. Must not throw: loading errors of the embedded or the override file are logged and the
    /// registry stays usable (empty or partially filled).
    /// </summary>
    public PublisherRegistry(IAppPaths paths, ILogger<PublisherRegistry> logger)
    {
        Paths = paths;
        _logger = logger;
        _logger.LogDebug("PublisherRegistry created (loading not implemented yet)");
    }

    /// <summary>Application paths (for the override file).</summary>
    public IAppPaths Paths { get; }

    /// <inheritdoc />
    public IReadOnlyList<string> PublisherNames =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.26");

    /// <inheritdoc />
    public IReadOnlySet<string> SingleWordPublisherKeywords =>
        throw new NotImplementedException("core-metadata: see docs/spec/04-filename-parser.md §1.4");

#pragma warning disable CS0067 // stub: raised once Update is implemented (core-metadata)
    /// <inheritdoc />
    public event EventHandler? Changed;
#pragma warning restore CS0067

    /// <inheritdoc />
    public (string Imprint, string Publisher) GetPublisher(string publisher) =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.26 get_publisher, U-20");

    /// <inheritdoc />
    public void Update(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> data)
        => throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.26 update_publishers");
}
