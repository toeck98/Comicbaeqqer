using Comicbaecker.Core.Metadata;
using Comicbaecker.Core.Text;
using Microsoft.Extensions.Logging;

namespace Comicbaecker.Core.FilenameParsing;

/// <summary>
/// Filename parsing service (Python <c>utils.parse_filename</c> dispatcher spec 02 §1.6 and
/// <c>ComicArchive.metadata_from_filename</c> spec 03 §4.10). TOTAL: never throws, never loops (GH #639, KI-REQ-08);
/// a fuzz test with a 1 s timeout per call guards it (spec 04 §4 rule 4). Uses an immutable LexerKeywords table built from
/// <see cref="IPublisherRegistry.SingleWordPublisherKeywords"/> and rebuilt on <see cref="IPublisherRegistry.Changed"/>.
/// Thread-safe singleton. Module core-filename-parser.
/// </summary>
public interface IFilenameParser
{
    /// <summary>Parses the basename of <paramref name="fileName"/> with the selected parser.</summary>
    FilenameParseResult Parse(string fileName, FilenameParserOptions options);

    /// <summary>
    /// Builds a NEW metadata object from the file name (spec 03 §4.10 mapping: alternate_number, issue, issue_count,
    /// publisher, series, title, volume, volume_count, year, scan_info=remainder; FCBD -> Format "FCBD" + tag "FCBD"; c2c ->
    /// tag "c2c"; annual -> Format "Annual"; protofolius format overrides). Uses StrictNumbers for numeric fields.
    /// For folder archives pass the folder name. IsEmpty is derived (not forced false).
    /// </summary>
    GenericMetadata ExtractMetadata(string fileName, FilenameParserOptions options);
}

/// <summary>Default <see cref="IFilenameParser"/> (module core-filename-parser).</summary>
public sealed class FilenameParser : IFilenameParser
{
    private readonly ILogger<FilenameParser> _logger;

    /// <summary>Creates the service (must not throw; keyword table is built lazily).</summary>
    public FilenameParser(IPublisherRegistry publishers, ILogger<FilenameParser> logger)
    {
        Publishers = publishers;
        _logger = logger;
    }

    /// <summary>Publisher registry (keyword source).</summary>
    public IPublisherRegistry Publishers { get; }

    /// <inheritdoc />
    public FilenameParseResult Parse(string fileName, FilenameParserOptions options)
    {
        _logger.LogTrace("Parsing {FileName}", fileName);
        throw new NotImplementedException("core-filename-parser: see docs/spec/02-utils-issuestring-publishers.md §1.6, docs/spec/04-filename-parser.md §4");
    }

    /// <inheritdoc />
    public GenericMetadata ExtractMetadata(string fileName, FilenameParserOptions options) =>
        throw new NotImplementedException("core-filename-parser: see docs/spec/03-archives.md §4.10");
}
