using System.Text;
using System.Text.Json;
using ComicBaeqqer.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Core.Text;

/// <summary>Default <see cref="IPublisherRegistry"/> (module core-metadata).</summary>
public sealed class PublisherRegistry : IPublisherRegistry
{
    /// <summary>Embedded resource name of the bundled publishers.json.</summary>
    public const string EmbeddedResourceName = "ComicBaeqqer.Core.Text.Resources.publishers.json";

    private static readonly JsonDocumentOptions JsonOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private readonly ILogger<PublisherRegistry> _logger;
    private readonly object _gate = new();
    private Snapshot? _snapshot;

    /// <summary>
    /// Creates the registry. Must not throw and does no I/O: the embedded and the override file are loaded lazily on first use;
    /// loading errors are logged and the registry stays usable (empty or partially filled).
    /// </summary>
    public PublisherRegistry(IAppPaths paths, ILogger<PublisherRegistry> logger)
    {
        Paths = paths;
        _logger = logger;
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <summary>Test seam: with <paramref name="loadFiles"/> false the registry starts empty (no bundled data, no override file).</summary>
    internal PublisherRegistry(IAppPaths paths, ILogger<PublisherRegistry> logger, bool loadFiles)
        : this(paths, logger)
    {
        if (!loadFiles)
        {
            _snapshot = new Snapshot([]);
        }
    }

    /// <summary>Application paths (for the override file).</summary>
    public IAppPaths Paths { get; }

    /// <inheritdoc />
    public IReadOnlyList<string> PublisherNames => Current.Entries.Select(e => e.Name).ToArray();

    /// <inheritdoc />
    public IReadOnlySet<string> SingleWordPublisherKeywords => Current.Keywords;

    private Snapshot Current => Volatile.Read(ref _snapshot) ?? Load();

    /// <inheritdoc />
    public (string Imprint, string Publisher) GetPublisher(string publisher)
    {
        if (publisher is null)
        {
            return ("", "");
        }

        var folded = UnicodeText.CaseFold(publisher);
        foreach (var entry in Current.Entries)
        {
            if (folded == entry.FoldedName)
            {
                return ("", entry.Name);
            }

            if (entry.Aliases.TryGetValue(folded, out var imprint))
            {
                return (imprint, entry.Name);
            }
        }

        return ("", publisher);
    }

    /// <inheritdoc />
    public void Update(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> data)
    {
        if (data is null || data.Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            var current = Volatile.Read(ref _snapshot) ?? Load();
            Volatile.Write(ref _snapshot, Merge(current, data));
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static Snapshot Merge(Snapshot current, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> data)
    {
        // Copy-on-write: a published snapshot is never mutated.
        var entries = current.Entries.Select(e => new Entry(e.Name, e.FoldedName, new Dictionary<string, string>(e.Aliases))).ToList();
        foreach (var (name, aliases) in data)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var folded = UnicodeText.CaseFold(name);
            var entry = entries.Find(e => e.FoldedName == folded);
            if (entry is null)
            {
                entry = new Entry(name, folded, []);
                entries.Add(entry);
            }

            if (aliases is null)
            {
                continue;
            }

            foreach (var (alias, imprint) in aliases)
            {
                if (alias is not null)
                {
                    entry.Aliases[UnicodeText.CaseFold(alias)] = imprint ?? "";
                }
            }
        }

        return new Snapshot(entries);
    }

    private Snapshot Load()
    {
        lock (_gate)
        {
            if (_snapshot is not null)
            {
                return _snapshot;
            }

            var snapshot = new Snapshot([]);
            try
            {
                using var stream = typeof(PublisherRegistry).Assembly.GetManifestResourceStream(EmbeddedResourceName)
                    ?? throw new InvalidOperationException("embedded publishers.json not found");
                using var doc = JsonDocument.Parse(stream, JsonOptions);
                snapshot = Merge(snapshot, ReadData(doc.RootElement));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load publishers.json; there are no publishers or imprints loaded");
            }

            string? file = null;
            try
            {
                file = Paths.PublishersOverrideFile;
                if (!string.IsNullOrEmpty(file) && File.Exists(file))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8), JsonOptions);
                    snapshot = Merge(snapshot, ReadData(doc.RootElement));
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load publishers from {File}", file);
            }

            Volatile.Write(ref _snapshot, snapshot);
            return snapshot;
        }
    }

    /// <summary>Validates "object of objects with string values" and returns it in document order.</summary>
    private static Dictionary<string, IReadOnlyDictionary<string, string>> ReadData(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("publishers file must be a JSON object of objects");
        }

        var result = new Dictionary<string, IReadOnlyDictionary<string, string>>();
        foreach (var pub in root.EnumerateObject())
        {
            if (pub.Value.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException($"publisher '{pub.Name}' must be a JSON object");
            }

            var aliases = new Dictionary<string, string>();
            foreach (var alias in pub.Value.EnumerateObject())
            {
                if (alias.Value.ValueKind != JsonValueKind.String)
                {
                    throw new FormatException($"alias '{alias.Name}' of '{pub.Name}' must be a string");
                }

                aliases[alias.Name] = alias.Value.GetString()!;
            }

            result[pub.Name] = aliases;
        }

        return result;
    }

    private sealed record Entry(string Name, string FoldedName, Dictionary<string, string> Aliases);

    private sealed class Snapshot
    {
        public Snapshot(List<Entry> entries)
        {
            Entries = entries;
            Keywords = entries.Select(e => e.FoldedName).Where(n => !n.Contains(' ')).ToHashSet(StringComparer.Ordinal);
        }

        public List<Entry> Entries { get; }

        public IReadOnlySet<string> Keywords { get; }
    }
}
