namespace ComicBaeqqer.Core.Results;

/// <summary>
/// Result of one operation on one file (KI-REQ-03/04). Every batch returns one <see cref="FileResult"/> per input file;
/// per-file errors never abort the batch. <see cref="Message"/> always names the concrete reason (OS error text,
/// parser error with position, HTTP status – KI-REQ-11). Derived records (e.g. <c>AutoTagFileResult</c> in
/// ComicBaeqqer.Tagging) add operation specific details. FROZEN shared contract.
/// </summary>
/// <param name="Path">Absolute server path of the input file (the original path for renames/exports).</param>
/// <param name="Status">Outcome.</param>
/// <param name="Message">Human readable reason (English; logged and shown in the jobs panel). Null for plain success.</param>
public record FileResult(string Path, OperationStatus Status, string? Message = null)
{
    /// <summary>New path after a rename/move/export (CLI-2/CLI-3: always the path actually used, incl. " (1)" suffixes).</summary>
    public string? NewPath { get; init; }

    /// <summary>Non-fatal warnings (e.g. unsupported credit roles dropped, list values containing commas, KI #617).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Optional machine readable sub-reason, e.g. <c>"existing-tags"</c>, <c>"read-only"</c>, <c>"unchanged"</c>, <c>"dry-run"</c>, <c>"conflict"</c>.</summary>
    public string? Detail { get; init; }

    /// <summary>UTC time the result was produced.</summary>
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Creates a success result.</summary>
    public static FileResult Ok(string path, string? message = null) => new(path, OperationStatus.Success, message);

    /// <summary>Creates a non-success result.</summary>
    public static FileResult Fail(string path, OperationStatus status, string message) => new(path, status, message);
}
