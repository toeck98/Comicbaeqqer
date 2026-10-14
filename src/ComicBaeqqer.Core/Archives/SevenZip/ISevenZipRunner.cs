using ComicBaeqqer.Core.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ComicBaeqqer.Core.Archives.SevenZip;

/// <summary>Which 7-Zip build was found (plan 01 "Entscheidungen": both accepted, logged at startup).</summary>
public enum SevenZipVariant
{
    /// <summary>Not configured / not found.</summary>
    None,

    /// <summary>Official 7-Zip (7z.exe on Windows, 7zz on Linux).</summary>
    Official,

    /// <summary>p7zip (Linux "7z").</summary>
    P7Zip,
}

/// <summary>Availability of the 7-Zip tool (settings page: path, version, status green/red, "Erneut prüfen").</summary>
/// <param name="Available">True if the executable ran and its banner was recognised.</param>
/// <param name="Path">Configured path.</param>
/// <param name="Version">Version text from the banner (e.g. "24.08"), null if unknown.</param>
/// <param name="Variant">Detected variant.</param>
/// <param name="Message">English status/error message (not configured, not found, failed to start ...).</param>
/// <param name="CheckedUtc">Time of the check.</param>
public sealed record SevenZipStatus(bool Available, string Path, string? Version, SevenZipVariant Variant, string? Message, DateTimeOffset CheckedUtc);

/// <summary>Error kinds mapped from 7-Zip exit codes and stderr (plan 01 "Exit-Codes").</summary>
public enum SevenZipErrorKind
{
    /// <summary>Exit code 1 – warning (logged; result must be verified).</summary>
    Warning,

    /// <summary>Exit code 2 – fatal (corrupt archive, data error).</summary>
    Fatal,

    /// <summary>"Wrong password" / encrypted archive.</summary>
    PasswordProtected,

    /// <summary>"Can not open the file as archive".</summary>
    NotAnArchive,

    /// <summary>"Data error" / CRC failed.</summary>
    DataError,

    /// <summary>Exit code 7 – command line error (bug in ComicBaeqqer).</summary>
    CommandLine,

    /// <summary>Exit code 8 – not enough memory.</summary>
    OutOfMemory,

    /// <summary>Exit code 255 / cancelled by us.</summary>
    Cancelled,

    /// <summary>Timeout reached (process tree killed).</summary>
    Timeout,

    /// <summary>7-Zip not configured or not found.</summary>
    NotAvailable,

    /// <summary>Extraction produced an entry outside the target directory (zip-slip, SRC-10) or exceeded the size limit.</summary>
    SuspiciousArchive,
}

/// <summary>A 7-Zip failure; message always names the archive (KI-REQ-11).</summary>
public sealed class SevenZipException : ComicBaeqqerException
{
    /// <summary>Creates the exception.</summary>
    public SevenZipException(string archivePath, SevenZipErrorKind kind, string message, int? exitCode = null, string? standardError = null, Exception? inner = null)
        : base(message, archivePath, kind is SevenZipErrorKind.NotAvailable or SevenZipErrorKind.PasswordProtected ? OperationStatus.Unsupported : OperationStatus.ReadFailed, inner)
    {
        Kind = kind;
        ExitCode = exitCode;
        StandardError = standardError;
    }

    /// <summary>Error kind.</summary>
    public SevenZipErrorKind Kind { get; }

    /// <summary>Process exit code if the process ran.</summary>
    public int? ExitCode { get; }

    /// <summary>Captured stderr (diagnostics).</summary>
    public string? StandardError { get; }
}

/// <summary>Result of one 7-Zip invocation.</summary>
/// <param name="ExitCode">Exit code (0 or 1 when returned; other codes throw).</param>
/// <param name="StandardOutput">Captured stdout text (UTF-8, -sccUTF-8) – empty when output was streamed.</param>
/// <param name="StandardError">Captured stderr.</param>
public sealed record SevenZipResult(int ExitCode, string StandardOutput, string StandardError);

/// <summary>
/// Runs the 7-Zip console tool safely (docs/plans/01-7zip-integration.md "ISevenZipRunner"): no shell,
/// <c>ProcessStartInfo.ArgumentList</c> only, always <c>-y -bd -sccUTF-8 -p&lt;dummy&gt;</c>, stdin closed immediately, timeout +
/// CancellationToken kill the whole process tree, exit codes + stderr mapped to <see cref="SevenZipException"/>, server-wide
/// SemaphoreSlim (MaxParallelProcesses). All archive paths were policy-checked by the caller. Thread-safe singleton.
/// Module core-archives.
/// </summary>
public interface ISevenZipRunner
{
    /// <summary>Last known status (cheap; does not run the tool).</summary>
    SevenZipStatus Status { get; }

    /// <summary>Checks availability/version (runs <c>7z i</c> or parses the banner). Logged at startup; "Erneut prüfen" calls it with refresh.</summary>
    Task<SevenZipStatus> CheckAsync(CancellationToken cancellationToken);

    /// <summary>Lists an archive with <c>l -slt</c> and parses it (<see cref="SevenZipListParser"/>).</summary>
    Task<SevenZipListing> ListAsync(string archivePath, CancellationToken cancellationToken);

    /// <summary>Extracts one entry to stdout (<c>e -so archive -- entry</c>) and returns its bytes (max size enforced).</summary>
    Task<byte[]> ReadEntryAsync(string archivePath, string entryName, long maxBytes, CancellationToken cancellationToken);

    /// <summary>Extracts the whole archive into <paramref name="targetDirectory"/> (<c>x -o</c>) and verifies every extracted path stays inside (zip-slip, SRC-10).</summary>
    Task ExtractAllAsync(string archivePath, string targetDirectory, CancellationToken cancellationToken);

    /// <summary>Runs arbitrary 7-Zip arguments (add/delete on temp copies; the default switches are appended automatically).</summary>
    Task<SevenZipResult> RunAsync(IReadOnlyList<string> arguments, string? workingDirectory, string archivePathForMessages, CancellationToken cancellationToken);
}

/// <summary>Default <see cref="ISevenZipRunner"/> (module core-archives).</summary>
public sealed class SevenZipRunner : ISevenZipRunner
{
    private readonly ILogger<SevenZipRunner> _logger;

    /// <summary>Creates the runner (no process is started in the constructor).</summary>
    public SevenZipRunner(IOptions<SevenZipOptions> options, ILogger<SevenZipRunner> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options.Value;
        _logger = logger;
        Status = new SevenZipStatus(false, Options.Path, null, SevenZipVariant.None, "Not checked yet", DateTimeOffset.MinValue);
    }

    /// <summary>Options.</summary>
    public SevenZipOptions Options { get; }

    /// <inheritdoc />
    public SevenZipStatus Status { get; private set; }

    /// <inheritdoc />
    public Task<SevenZipStatus> CheckAsync(CancellationToken cancellationToken)
    {
        _logger.LogDebug("Checking 7-Zip at {Path}", Options.Path);
        throw new NotImplementedException("core-archives: see docs/plans/01-7zip-integration.md (Konfiguration, Entscheidungen 2)");
    }

    /// <inheritdoc />
    public Task<SevenZipListing> ListAsync(string archivePath, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/plans/01-7zip-integration.md (Befehle: l -slt)");

    /// <inheritdoc />
    public Task<byte[]> ReadEntryAsync(string archivePath, string entryName, long maxBytes, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/plans/01-7zip-integration.md (Befehle: e -so)");

    /// <inheritdoc />
    public Task ExtractAllAsync(string archivePath, string targetDirectory, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/plans/01-7zip-integration.md (Entpack-Cache, Sicherheit)");

    /// <inheritdoc />
    public Task<SevenZipResult> RunAsync(IReadOnlyList<string> arguments, string? workingDirectory, string archivePathForMessages, CancellationToken cancellationToken) =>
        throw new NotImplementedException("core-archives: see docs/plans/01-7zip-integration.md (ISevenZipRunner)");
}
