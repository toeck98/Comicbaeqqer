using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Core.FilenameParsing;

/// <summary>
/// Default <see cref="IFilenameParser"/> (module core-filename-parser): dispatcher over the original and the complicated
/// parser (spec 02 §1.6) and the metadata mapping (spec 03 §4.10). Total: never throws (GH #639, KI-REQ-08).
/// The keyword table is immutable and rebuilt (lazily) when the publisher registry raises <c>Changed</c> (FN-15).
/// </summary>
public sealed class FilenameParser : IFilenameParser
{
    /// <summary>Longest file name that is parsed (R3); longer input yields an empty result with an error.</summary>
    internal const int MaxFileNameLength = 4096;

    private readonly ILogger<FilenameParser> _logger;
    private LexerKeywords? _keywords;
    private int _fn2DictWarned;

    /// <summary>Creates the service (must not throw; keyword table is built lazily).</summary>
    public FilenameParser(IPublisherRegistry publishers, ILogger<FilenameParser> logger)
    {
        Publishers = publishers;
        _logger = logger;
        Publishers.Changed += OnPublishersChanged;
    }

    /// <summary>Publisher registry (keyword source).</summary>
    public IPublisherRegistry Publishers { get; }

    private LexerKeywords Keywords => Volatile.Read(ref _keywords) ?? BuildKeywords();

    /// <inheritdoc />
    public FilenameParseResult Parse(string fileName, FilenameParserOptions options)
    {
        options ??= FilenameParserOptions.Default;
        if (string.IsNullOrEmpty(fileName))
        {
            return new FilenameParseResult(new FilenameInfo());
        }

        if (fileName.Length > MaxFileNameLength)
        {
            // Real file names are at most 255 characters; beyond the cap the token-list algorithms degrade quadratically (KI-REQ-08).
            return new FilenameParseResult(new FilenameInfo(), "File name too long to parse");
        }

        _logger.LogTrace("Parsing {FileName}", fileName);
        try
        {
            // SplitWords (wordninja) has no port: documented no-op (U-15). Inserting spaces at guessed word borders would
            // also drop every non-ASCII character in the reference implementation.
            return options.Parser switch
            {
                FilenameParserKind.Original => new FilenameParseResult(OriginalFilenameParser.Parse(fileName)),
                FilenameParserKind.ComicFn2Dict => ParseComplicated(fileName, options, warnFn2Dict: true),
                _ => ParseComplicated(fileName, options, warnFn2Dict: false),
            };
        }
        catch (FilenameParseException ex)
        {
            _logger.LogWarning("Filename parser gave up on '{FileName}': {Message}", fileName, ex.Message);
            return new FilenameParseResult(new FilenameInfo(), ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Filename parsing failed for '{FileName}'", fileName);
            return new FilenameParseResult(new FilenameInfo(), "Filename parsing failed: " + ex.Message);
        }
    }

    /// <inheritdoc />
    public GenericMetadata ExtractMetadata(string fileName, FilenameParserOptions options)
    {
        var info = Parse(fileName, options).Info;
        var md = new GenericMetadata
        {
            AlternateNumber = Text(info.Alternate),
            Issue = Text(info.Issue),
            IssueCount = StrictNumbers.ParseOptionalInt(info.IssueCount),
            Publisher = Text(info.Publisher),
            Series = Text(info.Series),
            Title = Text(info.Title),
            Volume = StrictNumbers.ParseOptionalInt(info.Volume),
            VolumeCount = StrictNumbers.ParseOptionalInt(info.VolumeCount),
            Year = StrictNumbers.ParseOptionalInt(info.Year),
            ScanInfo = Text(info.Remainder),
        };
        if (info.Fcbd)
        {
            md.Format = "FCBD";
            md.Tags.Add("FCBD");
        }

        if (info.C2C)
        {
            md.Tags.Add("c2c");
        }

        if (info.Annual)
        {
            md.Format = "Annual";
        }

        if (info.Format != "")
        {
            md.Format = info.Format;
        }

        return md;
    }

    private static string? Text(string value) => value.Length == 0 ? null : value;

    private FilenameParseResult ParseComplicated(string fileName, FilenameParserOptions options, bool warnFn2Dict)
    {
        if (warnFn2Dict && Interlocked.Exchange(ref _fn2DictWarned, 1) == 0)
        {
            _logger.LogWarning("Filename parser 'comicfn2dict' is not available in this build; using the 'complicated' parser");
        }

        var tokens = new List<LexItem>(FilenameLexer.Lex(fileName, options.AllowIssueStartWithLetter || options.ProtofoliusIssueNumberScheme, Keywords));
        var result = ComplicatedFilenameParser.Parse(tokens, options);
        if (result.Error is not null)
        {
            _logger.LogInformation("Issue parsing filename: '{FileName}': {Error}", fileName, result.Error);
        }

        return result;
    }

    private LexerKeywords BuildKeywords()
    {
        LexerKeywords table;
        try
        {
            table = LexerKeywords.WithPublishers(Publishers.SingleWordPublisherKeywords);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Could not read the publisher keywords; using static keywords only");
            table = LexerKeywords.Default;
        }

        Volatile.Write(ref _keywords, table);
        return table;
    }

    private void OnPublishersChanged(object? sender, EventArgs e) => Volatile.Write(ref _keywords, null);
}
