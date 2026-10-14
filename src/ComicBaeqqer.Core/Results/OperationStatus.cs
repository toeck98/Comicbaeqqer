namespace ComicBaeqqer.Core.Results;

/// <summary>
/// Explicit per-file result status of every operation and batch (KI-REQ-04, docs/ARCHITECTURE.md
/// "Cross-cutting rules"). UI actions (remove from list, retry, manual selection) depend ONLY on this value
/// (fixes #841, #815, GD-13). FROZEN shared contract.
/// </summary>
public enum OperationStatus
{
    /// <summary>Operation completed and (for writes) was verified by re-reading (KI-REQ-02).</summary>
    Success = 0,

    /// <summary>Identification found no candidate.</summary>
    NoMatch,

    /// <summary>Identification found candidate(s) but the cover score was too weak (spec 06 §3.4 "bad cover score").</summary>
    LowConfidence,

    /// <summary>Several equally good candidates; the user has to choose (auto-tag review queue, spec 09 §9).</summary>
    MultipleMatches,

    /// <summary>Fetching data from the metadata source failed (network, API key, not found). Nothing was written (SRC-02).</summary>
    FetchFailed,

    /// <summary>The rate limiter's maximum wait was exceeded (KI-REQ-06, #692). Never reported as NoMatch.</summary>
    RateLimited,

    /// <summary>Reading the file/archive/tags failed (corrupt archive, permission, vanished file, not a comic).</summary>
    ReadFailed,

    /// <summary>Writing failed or the verification after the write failed; the original file is untouched (KI-REQ-02).</summary>
    WriteFailed,

    /// <summary>Intentionally not processed (read-only archive, existing tags with "skip existing", unchanged name, dry-run, conflict policy, missing project file).</summary>
    Skipped,

    /// <summary>
    /// The file cannot be processed in this installation: 7-Zip not configured/found, password-protected archive, writing a
    /// format that needs conversion without confirmation (docs/plans/01-7zip-integration.md). Not retryable by the user.
    /// </summary>
    Unsupported,

    /// <summary>The batch/operation was cancelled before this file was completed.</summary>
    Cancelled,
}

/// <summary>Helpers for <see cref="OperationStatus"/> (complete).</summary>
public static class OperationStatusExtensions
{
    /// <summary>True for error statuses the user may retry ("retry failed" in the jobs panel).</summary>
    public static bool IsFailure(this OperationStatus status) =>
        status is OperationStatus.FetchFailed or OperationStatus.RateLimited or OperationStatus.ReadFailed or OperationStatus.WriteFailed;

    /// <summary>True for statuses that need a manual decision in the auto-tag review (spec 09 §9).</summary>
    public static bool NeedsReview(this OperationStatus status) =>
        status is OperationStatus.LowConfidence or OperationStatus.MultipleMatches;
}
