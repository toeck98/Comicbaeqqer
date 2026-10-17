using ComicBaeqqer.Core.Diagnostics;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ComicBaeqqer.Core.Archives.SevenZip;

/// <summary>Result of parsing the output of <c>7z i</c>.</summary>
/// <param name="Recognised">True if a 7-Zip banner was found.</param>
/// <param name="Version">Version text (e.g. "24.08").</param>
/// <param name="Variant">Official 7-Zip or p7zip.</param>
/// <param name="Formats">Lower-case names of the formats listed in the "Formats:" section.</param>
public sealed record SevenZipInfo(bool Recognised, string? Version, SevenZipVariant Variant, IReadOnlySet<string> Formats);

/// <summary>Pure parser of the banner and the "Formats:" section of <c>7z i</c> (recorded fixtures, no 7-Zip needed).</summary>
public static partial class SevenZipInfoParser
{
    [GeneratedRegex(@"^\s*(?<p7>p7zip\s+Version\s+|7-Zip(?:\s+\((?:a|r|z)\))?(?:\s+\[\d+\])?\s+)(?<v>\d+(?:\.\d+)*)", RegexOptions.CultureInvariant)]
    private static partial Regex BannerRegex();

    /// <summary>Parses the text printed by <c>7z i</c>.</summary>
    public static SevenZipInfo Parse(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        string? version = null;
        var variant = SevenZipVariant.None;
        foreach (var line in lines.Take(8))
        {
            var match = BannerRegex().Match(line);
            if (match.Success && version is null)
            {
                version = match.Groups["v"].Value;
                variant = match.Groups["p7"].Value.StartsWith("p7zip", StringComparison.Ordinal) ? SevenZipVariant.P7Zip : SevenZipVariant.Official;
            }

            // p7zip 16.02 prints "7-Zip [64] 16.02 : ..." followed by "p7zip Version 16.02 (...)".
            if (line.TrimStart().StartsWith("p7zip", StringComparison.OrdinalIgnoreCase))
            {
                variant = SevenZipVariant.P7Zip;
                version ??= match.Success ? match.Groups["v"].Value : null;
            }
        }

        var formats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inFormats = false;
        foreach (var line in lines)
        {
            if (!inFormats)
            {
                inFormats = line.Trim().Equals("Formats:", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (line.Trim().Length == 0)
            {
                if (formats.Count > 0)
                {
                    break;
                }

                continue;
            }

            var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var index = 0;
            if (index < tokens.Length && tokens[index].All(char.IsDigit))
            {
                index++; // "0 C...F....  7z  7z  signature" (7-Zip 15+) starts with a level/index column
            }

            while (index < tokens.Length && IsFlagsToken(tokens[index]))
            {
                index++; // one or two flag columns ("C...F....c.a.m+.. w...0" for 7z, "......" for the others)
            }

            if (index < tokens.Length)
            {
                formats.Add(tokens[index].ToLowerInvariant());
            }
        }

        return new SevenZipInfo(version is not null, version, variant, formats);
    }

    // Format names never contain a dot; the flag columns always do ("C...F....c.a.m+..", "w...0", "wu.n1", "......").
    private static bool IsFlagsToken(string token) => token.Contains('.') && token.All(c => char.IsLetterOrDigit(c) || c is '.' or '+');
}

/// <summary>Default <see cref="ISevenZipRunner"/> (module core-archives).</summary>
public sealed class SevenZipRunner : ISevenZipRunner
{
    private const long MaxTextOutputBytes = 64L * 1024 * 1024;
    private const int MaxStderrBytes = 1024 * 1024;

    private readonly ILogger<SevenZipRunner> _logger;
    private readonly SemaphoreSlim _gate;
    private volatile SevenZipStatus _status;

    /// <summary>Creates the runner (no process is started in the constructor).</summary>
    public SevenZipRunner(IOptions<SevenZipOptions> options, ILogger<SevenZipRunner> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options.Value;
        _logger = logger;
        _gate = new SemaphoreSlim(Math.Max(1, Options.MaxParallelProcesses));
        _status = new SevenZipStatus(false, Options.Path, null, SevenZipVariant.None, "Not checked yet", DateTimeOffset.MinValue);
    }

    /// <summary>Options.</summary>
    public SevenZipOptions Options { get; }

    /// <inheritdoc />
    public SevenZipStatus Status => _status;

    /// <inheritdoc />
    public async Task<SevenZipStatus> CheckAsync(CancellationToken cancellationToken)
    {
        _logger.LogDebug("Checking 7-Zip at {Path}", Options.Path);
        var now = DateTimeOffset.UtcNow;
        SevenZipStatus status;
        if (string.IsNullOrWhiteSpace(Options.Path))
        {
            status = Unavailable(now, "7-Zip is not configured (ComicBaeqqer:Tools:SevenZip:Path is empty)");
        }
        else if (HasDirectoryPart(Options.Path) && !File.Exists(Options.Path))
        {
            status = Unavailable(now, $"7-Zip executable '{Options.Path}' was not found");
        }
        else
        {
            try
            {
                var raw = await ExecAsync(["i"], null, Options.Path, MaxTextOutputBytes, cancellationToken).ConfigureAwait(false);
                var info = SevenZipInfoParser.Parse(Encoding.UTF8.GetString(raw.Stdout));
                if (!info.Recognised || raw.ExitCode is not (0 or 1))
                {
                    status = Unavailable(now, $"'{Options.Path}' did not answer like 7-Zip (exit code {raw.ExitCode}); check the configured path");
                }
                else
                {
                    status = new SevenZipStatus(true, Options.Path, info.Version, info.Variant, null, now) { Formats = info.Formats };
                    status = status with { Message = Describe(status) };
                }
            }
            catch (SevenZipException ex)
            {
                status = Unavailable(now, ex.Message);
            }
        }

        _status = status;
        _logger.LogInformation("7-Zip check: available={Available} version={Version} variant={Variant} {Message}", status.Available, status.Version, status.Variant, status.Message);
        return status;
    }

    /// <inheritdoc />
    public async Task<SevenZipListing> ListAsync(string archivePath, CancellationToken cancellationToken)
    {
        await EnsureAvailableAsync(archivePath, cancellationToken).ConfigureAwait(false);
        var raw = await ExecAsync(["l", "-slt", "--", archivePath], null, archivePath, MaxTextOutputBytes, cancellationToken).ConfigureAwait(false);
        var text = Encoding.UTF8.GetString(raw.Stdout);
        Throw(raw.ExitCode, archivePath, raw.Stderr, text);
        return SevenZipListParser.Parse(archivePath, text);
    }

    /// <inheritdoc />
    public async Task<byte[]> ReadEntryAsync(string archivePath, string entryName, long maxBytes, CancellationToken cancellationToken)
    {
        await EnsureAvailableAsync(archivePath, cancellationToken).ConfigureAwait(false);
        var raw = await ExecAsync(["e", "-so", "-spd", "--", archivePath, entryName], null, archivePath, Math.Max(0, maxBytes), cancellationToken, binary: true).ConfigureAwait(false);
        if (raw.Overflow)
        {
            throw new SevenZipException(archivePath, SevenZipErrorKind.SuspiciousArchive, $"Entry '{entryName}' in archive '{archivePath}' exceeds the size limit of {maxBytes} bytes");
        }

        Throw(raw.ExitCode, archivePath, raw.Stderr, null);
        if (raw.Stdout.Length == 0)
        {
            // 7-Zip exits with 0 and prints nothing for an entry that does not exist: tell that apart from an empty file.
            var listing = await ListAsync(archivePath, cancellationToken).ConfigureAwait(false);
            var wanted = entryName.Replace('\\', '/');
            if (!listing.Entries.Any(e => !e.IsDirectory && string.Equals(e.Path, wanted, StringComparison.Ordinal) && e.Size is null or 0))
            {
                throw new SevenZipException(archivePath, SevenZipErrorKind.Fatal, $"Entry '{entryName}' was not found in archive '{archivePath}'", raw.ExitCode, raw.Stderr);
            }
        }

        return raw.Stdout;
    }

    /// <inheritdoc />
    public async Task ExtractAllAsync(string archivePath, string targetDirectory, CancellationToken cancellationToken)
    {
        var listing = await ListAsync(archivePath, cancellationToken).ConfigureAwait(false);
        if (listing.IsEncrypted)
        {
            throw new SevenZipException(archivePath, SevenZipErrorKind.PasswordProtected, $"Archive '{archivePath}' is password protected (not supported)");
        }

        foreach (var entry in listing.Entries)
        {
            if (!IsSafeEntryName(entry.Path))
            {
                throw new SevenZipException(archivePath, SevenZipErrorKind.SuspiciousArchive, $"Archive '{archivePath}' is suspicious: entry '{entry.Path}' points outside the target directory");
            }
        }

        var limit = Math.Max(1, Options.MaxExtractSizeMB) * 1024L * 1024L;
        if (listing.TotalSize > limit)
        {
            throw new SevenZipException(archivePath, SevenZipErrorKind.SuspiciousArchive, $"Archive '{archivePath}' is suspicious: unpacked size {listing.TotalSize} bytes exceeds the limit of {limit} bytes");
        }

        var target = Path.GetFullPath(targetDirectory);
        Directory.CreateDirectory(target);
        var trimmed = target.Length > 3 ? target.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : target;

        // R3: the listed sizes come from the (untrusted) archive headers; a lying archive would fill the disk before
        // VerifyExtraction runs. Watch the real size while 7-Zip is running and stop the process tree when it grows past the limit.
        using var watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var exceeded = 0;
        var watchdog = Task.Run(async () =>
        {
            try
            {
                while (!watchdogCts.IsCancellationRequested)
                {
                    await Task.Delay(100, watchdogCts.Token).ConfigureAwait(false);
                    if (ApproximateSize(target, limit) > limit)
                    {
                        Volatile.Write(ref exceeded, 1);
                        watchdogCts.Cancel();
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // finished or cancelled
            }
        });

        RawResult raw;
        try
        {
            raw = await ExecAsync(["x", "-aoa", "-spd", "-o" + trimmed, "--", archivePath], null, archivePath, MaxTextOutputBytes, watchdogCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (Volatile.Read(ref exceeded) == 1 && !cancellationToken.IsCancellationRequested)
        {
            throw new SevenZipException(archivePath, SevenZipErrorKind.SuspiciousArchive, $"Archive '{archivePath}' is suspicious: extracted size exceeds the limit of {limit} bytes");
        }
        finally
        {
            watchdogCts.Cancel();
            await watchdog.ConfigureAwait(false);
        }

        if (Volatile.Read(ref exceeded) == 1)
        {
            throw new SevenZipException(archivePath, SevenZipErrorKind.SuspiciousArchive, $"Archive '{archivePath}' is suspicious: extracted size exceeds the limit of {limit} bytes");
        }

        Throw(raw.ExitCode, archivePath, raw.Stderr, Encoding.UTF8.GetString(raw.Stdout));
        VerifyExtraction(archivePath, target, limit);
    }

    /// <inheritdoc />
    public async Task<SevenZipResult> RunAsync(IReadOnlyList<string> arguments, string? workingDirectory, string archivePathForMessages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Count == 0)
        {
            throw new ArgumentException("At least the 7-Zip command is required", nameof(arguments));
        }

        await EnsureAvailableAsync(archivePathForMessages, cancellationToken).ConfigureAwait(false);
        var raw = await ExecAsync(arguments, workingDirectory, archivePathForMessages, MaxTextOutputBytes, cancellationToken).ConfigureAwait(false);
        var text = Encoding.UTF8.GetString(raw.Stdout);
        Throw(raw.ExitCode, archivePathForMessages, raw.Stderr, text);
        return new SevenZipResult(raw.ExitCode, text, raw.Stderr);
    }

    /// <summary>False for absolute paths, drive letters and ".." segments (zip-slip, SRC-10).</summary>
    internal static bool IsSafeEntryName(string name)
    {
        var normalized = name.Replace('\\', '/');
        if (normalized.Length == 0 || normalized[0] == '/' || (normalized.Length >= 2 && normalized[1] == ':' && char.IsLetter(normalized[0])))
        {
            return false;
        }

        return !normalized.Split('/').Any(segment => segment == "..");
    }

    /// <summary>Maps exit codes and error text to <see cref="SevenZipException"/> (0 and 1 return).</summary>
    internal void Throw(int exitCode, string archivePath, string stderr, string? stdoutText)
    {
        if (exitCode == 0)
        {
            return;
        }

        if (exitCode == 1)
        {
            _logger.LogWarning("7-Zip finished with warnings for {Archive}: {Stderr}", archivePath, Truncate(stderr));
            return;
        }

        var diagnostics = stdoutText is null ? stderr : stderr + "\n" + Truncate(stdoutText, 8192);
        switch (exitCode)
        {
            case 7:
                throw new SevenZipException(archivePath, SevenZipErrorKind.CommandLine, $"7-Zip rejected the command line for '{archivePath}' (exit code 7, a bug in ComicBaeqqer)", exitCode, stderr);
            case 8:
                throw new SevenZipException(archivePath, SevenZipErrorKind.OutOfMemory, $"7-Zip ran out of memory while processing '{archivePath}' (exit code 8)", exitCode, stderr);
            case 255:
                throw new SevenZipException(archivePath, SevenZipErrorKind.Cancelled, $"7-Zip was stopped while processing '{archivePath}' (exit code 255)", exitCode, stderr);
        }

        if (diagnostics.Contains("Wrong password", StringComparison.OrdinalIgnoreCase)
            || diagnostics.Contains("Enter password", StringComparison.OrdinalIgnoreCase)
            || diagnostics.Contains("Cannot open encrypted archive", StringComparison.OrdinalIgnoreCase))
        {
            throw new SevenZipException(archivePath, SevenZipErrorKind.PasswordProtected, $"Archive '{archivePath}' is password protected (not supported)", exitCode, stderr);
        }

        if (diagnostics.Contains("Cannot open the file as archive", StringComparison.OrdinalIgnoreCase)
            || diagnostics.Contains("Can not open the file as archive", StringComparison.OrdinalIgnoreCase)
            || diagnostics.Contains("Is not archive", StringComparison.OrdinalIgnoreCase))
        {
            throw new SevenZipException(archivePath, SevenZipErrorKind.NotAnArchive, $"File '{archivePath}' is not a readable archive for this 7-Zip (cannot open the file as archive)", exitCode, stderr);
        }

        if (diagnostics.Contains("Data Error", StringComparison.OrdinalIgnoreCase) || diagnostics.Contains("CRC Failed", StringComparison.OrdinalIgnoreCase))
        {
            throw new SevenZipException(archivePath, SevenZipErrorKind.DataError, $"Archive '{archivePath}' is damaged (data error / CRC failed)", exitCode, stderr);
        }

        var detail = FirstErrorLine(diagnostics);
        throw new SevenZipException(archivePath, SevenZipErrorKind.Fatal, $"7-Zip failed on '{archivePath}' (exit code {exitCode}){(detail is null ? "" : ": " + detail)}", exitCode, stderr);
    }

    private static string Describe(SevenZipStatus status)
    {
        var formats = new (ArchiveFormat Format, string Label)[]
        {
            (ArchiveFormat.SevenZip, "7z"),
            (ArchiveFormat.Zip, "ZIP"),
            (ArchiveFormat.Tar, "TAR"),
            (ArchiveFormat.Rar, "RAR"),
        };
        var can = formats.Where(f => status.Supports(f.Format)).Select(f => f.Label).ToArray();
        var cannot = formats.Where(f => !status.Supports(f.Format)).Select(f => f.Label).ToArray();
        var variant = status.Variant == SevenZipVariant.P7Zip ? "p7zip" : "official";
        var text = $"7-Zip {status.Version} ({variant}) - can read: {(can.Length == 0 ? "nothing" : string.Join(", ", can))}";
        return cannot.Length == 0 ? text : text + $"; cannot read: {string.Join(", ", cannot)}";
    }

    private static SevenZipStatus Unavailable(DateTimeOffset now, string message) =>
        new(false, "", null, SevenZipVariant.None, message, now) { Formats = new HashSet<string>() };

    private static bool HasDirectoryPart(string path) => path.Contains('/') || path.Contains('\\');

    private static string Truncate(string text, int max = 2000) => text.Length <= max ? text : text[..max] + "...";

    private static string? FirstErrorLine(string text) =>
        text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase) && l.Length > 0);

    private async Task EnsureAvailableAsync(string archivePath, CancellationToken cancellationToken)
    {
        if (_status.CheckedUtc == DateTimeOffset.MinValue)
        {
            await CheckAsync(cancellationToken).ConfigureAwait(false);
        }

        if (!_status.Available)
        {
            throw new SevenZipException(archivePath, SevenZipErrorKind.NotAvailable, $"Cannot process '{archivePath}': {_status.Message ?? "7-Zip is not available"}");
        }
    }

    /// <summary>Sum of file sizes below <paramref name="directory"/>, stops counting once above <paramref name="stopAbove"/>; tolerant of files that vanish.</summary>
    private static long ApproximateSize(string directory, long stopAbove)
    {
        long total = 0;
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true };
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", options))
            {
                total += file.Length;
                if (total > stopAbove)
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the directory is being written to; try again on the next tick
        }

        return total;
    }

    private void VerifyExtraction(string archivePath, string target, long limit)
    {
        var root = target.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        long total = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false };
        foreach (var info in new DirectoryInfo(target).EnumerateFileSystemInfos("*", options))
        {
            var full = Path.GetFullPath(info.FullName);
            if (!full.StartsWith(root, comparison) || info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.LinkTarget is not null)
            {
                throw new SevenZipException(archivePath, SevenZipErrorKind.SuspiciousArchive, $"Archive '{archivePath}' is suspicious: extracted '{info.Name}' is a link or lies outside '{target}'");
            }

            if (info is FileInfo file)
            {
                total += file.Length;
                if (total > limit)
                {
                    throw new SevenZipException(archivePath, SevenZipErrorKind.SuspiciousArchive, $"Archive '{archivePath}' is suspicious: extracted size exceeds the limit of {limit} bytes");
                }
            }
        }
    }

    private sealed record RawResult(int ExitCode, byte[] Stdout, string Stderr, bool Overflow);

    /// <summary>One 7-Zip call with a span and metrics (command letter only, no arguments, no file contents; plan 10).</summary>
    private async Task<RawResult> ExecAsync(IReadOnlyList<string> args, string? workingDirectory, string archivePath, long maxStdoutBytes, CancellationToken cancellationToken, bool binary = false)
    {
        var command = args.Count > 0 ? args[0] : "";
        using var activity = ComicTelemetry.Start("sevenzip " + command);
        activity?.SetTag("sevenzip.command", command);
        ComicTelemetry.SetFile(activity, archivePath);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var outcome = "error";
        try
        {
            var raw = await ExecCoreAsync(args, workingDirectory, archivePath, maxStdoutBytes, cancellationToken, binary).ConfigureAwait(false);
            outcome = raw.ExitCode == 0 ? "ok" : "exit_" + raw.ExitCode;
            activity?.SetTag("sevenzip.exit_code", raw.ExitCode);
            if (raw.ExitCode > 1)
            {
                activity?.SetStatus(System.Diagnostics.ActivityStatusCode.Error, "exit code " + raw.ExitCode);
            }

            return raw;
        }
        catch (Exception ex)
        {
            ComicTelemetry.SetError(activity, ex);
            if (ex is SevenZipException { ExitCode: { } code })
            {
                activity?.SetTag("sevenzip.exit_code", code);
            }

            throw;
        }
        finally
        {
            var seconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds;
            var tags = new[] { new KeyValuePair<string, object?>("command", command), new KeyValuePair<string, object?>("outcome", outcome) };
            ComicTelemetry.SevenZipCalls.Add(1, tags);
            ComicTelemetry.SevenZipDuration.Record(seconds, tags);
        }
    }

    private async Task<RawResult> ExecCoreAsync(IReadOnlyList<string> args, string? workingDirectory, string archivePath, long maxStdoutBytes, CancellationToken cancellationToken, bool binary = false)
    {
        if (string.IsNullOrWhiteSpace(Options.Path))
        {
            throw new SevenZipException(archivePath, SevenZipErrorKind.NotAvailable, $"Cannot process '{archivePath}': 7-Zip is not configured");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var timeoutCts = Options.TimeoutSeconds > 0 ? new CancellationTokenSource(TimeSpan.FromSeconds(Options.TimeoutSeconds)) : new CancellationTokenSource();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            var startInfo = new ProcessStartInfo(Options.Path)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8,
            };
            if (!string.IsNullOrEmpty(workingDirectory))
            {
                startInfo.WorkingDirectory = workingDirectory;
            }

            // Switches directly after the command: everything behind "--" is taken literally by 7-Zip.
            startInfo.ArgumentList.Add(args[0]);
            foreach (var standard in StandardSwitches(args[0]))
            {
                startInfo.ArgumentList.Add(standard);
            }

            for (var i = 1; i < args.Count; i++)
            {
                startInfo.ArgumentList.Add(args[i]);
            }

            _logger.LogDebug("Running 7-Zip: {Command} (archive {Archive})", args[0], archivePath);
            using var process = new Process { StartInfo = startInfo };
            try
            {
                process.Start();
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException or UnauthorizedAccessException)
            {
                throw new SevenZipException(archivePath, SevenZipErrorKind.NotAvailable, $"Cannot process '{archivePath}': 7-Zip at '{Options.Path}' could not be started ({ex.Message})", null, null, ex);
            }

            try
            {
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // the process may already be gone
            }

            var overflow = false;
            var outTask = ReadLimitedAsync(process.StandardOutput.BaseStream, maxStdoutBytes, () => { overflow = true; Kill(process); });
            var errTask = ReadLimitedAsync(process.StandardError.BaseStream, MaxStderrBytes, () => { });
            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
                await Task.WhenAll(outTask, errTask).WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Kill(process);
                await AwaitQuietlyAsync(process, outTask, errTask).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                throw new SevenZipException(archivePath, SevenZipErrorKind.Timeout, $"7-Zip timed out after {Options.TimeoutSeconds} seconds while processing '{archivePath}'");
            }

            var stdout = await outTask.ConfigureAwait(false);
            var stderr = Encoding.UTF8.GetString(await errTask.ConfigureAwait(false));
            if (overflow && !binary)
            {
                throw new SevenZipException(archivePath, SevenZipErrorKind.Fatal, $"7-Zip produced more than {maxStdoutBytes} bytes of text output for '{archivePath}'", process.ExitCode, stderr);
            }

            return new RawResult(process.ExitCode, stdout, stderr, overflow);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Default switches (plan 01): -y -bd -sccUTF-8 and a dummy password so encrypted archives fail instead of prompting.
    /// The password switch is NOT used for add/update/delete: <c>a -pX</c> would ENCRYPT the new content.
    /// </summary>
    internal static IReadOnlyList<string> StandardSwitches(string command)
    {
        var readOnly = command is "l" or "e" or "x" or "t" or "i" or "h" or "b";
        return readOnly ? ["-y", "-bd", "-sccUTF-8", "-pcbq-no-password"] : ["-y", "-bd", "-sccUTF-8"];
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // already exited
        }
    }

    private static async Task AwaitQuietlyAsync(Process process, Task outTask, Task errTask)
    {
        try
        {
            using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
            await Task.WhenAll(outTask, errTask).WaitAsync(grace.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException)
        {
            // best effort: the process tree was killed
        }
    }

    private static async Task<byte[]> ReadLimitedAsync(Stream stream, long max, Action onOverflow)
    {
        var buffer = new byte[81920];
        using var collected = new MemoryStream();
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(buffer).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                if (collected.Length + read > max)
                {
                    collected.Write(buffer, 0, (int)Math.Max(0, max - collected.Length));
                    onOverflow();
                    break;
                }

                collected.Write(buffer, 0, read);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // the pipe was closed because the process was killed
        }

        return collected.ToArray();
    }
}
