namespace Comicbaecker.Core.Results;

/// <summary>
/// Base class of all Comicbaecker exceptions. Carries the affected file (KI-REQ-11) and the
/// <see cref="OperationStatus"/> a batch should record when it catches this exception. FROZEN shared contract.
/// Module specific exceptions derive from it (archive, template, metadata source, ...).
/// </summary>
public class ComicbaeckerException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">Message naming the concrete reason.</param>
    /// <param name="path">Affected file (absolute server path) or null.</param>
    /// <param name="status">Status to record in a batch.</param>
    /// <param name="inner">Inner exception.</param>
    public ComicbaeckerException(string message, string? path = null, OperationStatus status = OperationStatus.ReadFailed, Exception? inner = null)
        : base(message, inner)
    {
        Path = path;
        Status = status;
    }

    /// <summary>Affected file or directory (absolute server path) if any.</summary>
    public string? Path { get; }

    /// <summary>Status a batch should record for the file.</summary>
    public OperationStatus Status { get; }
}
