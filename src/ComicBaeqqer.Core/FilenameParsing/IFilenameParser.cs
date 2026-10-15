using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Core.FilenameParsing;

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
