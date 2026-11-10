using System.Diagnostics;

namespace ComicBaeqqer.Core.Diagnostics;

/// <summary>
/// Telemetry of one service operation that is not a job (duplicate search, image cleanup, library filing, folder sort, folder
/// operations, undo): one span named after the operation and the metrics "comicbaeqqer.operations" (tags: operation, status) and
/// "comicbaeqqer.operation.duration" (tags: operation, status). Status is "ok", "failed" or "cancelled". All members are cheap
/// no-ops without a listener (the metrics still count when a meter listener exists). Never put absolute paths or comic content in tags.
/// </summary>
public sealed class OperationScope : IDisposable
{
    /// <summary>Status value of a successful operation.</summary>
    public const string Ok = "ok";

    /// <summary>Status value of a failed operation (also set when an exception escaped).</summary>
    public const string Failed = "failed";

    /// <summary>Status value of a cancelled operation.</summary>
    public const string Cancelled = "cancelled";

    private readonly string _operation;
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly Activity? _activity;
    private string? _status;
    private bool _disposed;

    private OperationScope(string operation)
    {
        _operation = operation;
        _activity = ComicTelemetry.Source.StartActivity(operation, ActivityKind.Internal);
        _activity?.SetTag("operation.name", operation);
    }

    /// <summary>The span of the operation (null without listener).</summary>
    public Activity? Activity => _activity;

    /// <summary>Starts an operation. <paramref name="operation"/> is a stable lower-case name such as "folder rename".</summary>
    public static OperationScope Start(string operation) => new(operation);

    /// <summary>Starts an operation with the described path (<see cref="ComicTelemetry.DescribePath"/>) as "comic.file".</summary>
    public static OperationScope Start(string operation, string? path)
    {
        var scope = new OperationScope(operation);
        ComicTelemetry.SetFile(scope._activity, path);
        return scope;
    }

    /// <summary>Sets an attribute on the span.</summary>
    public OperationScope Tag(string key, object? value)
    {
        _activity?.SetTag(key, value);
        return this;
    }

    /// <summary>Sets the status; "failed" also marks the span as an error with <paramref name="detail"/> (a code, never a message with paths).</summary>
    public void Complete(string status, string? detail = null)
    {
        _status = status;
        if (_activity is null)
        {
            return;
        }

        _activity.SetTag("operation.status", status);
        if (status == Failed)
        {
            _activity.SetStatus(ActivityStatusCode.Error, detail ?? status);
        }
        else
        {
            _activity.SetStatus(ActivityStatusCode.Ok);
        }
    }

    /// <summary>Marks the operation as failed by an exception (type only, see <see cref="ComicTelemetry.SetError"/>); cancellation counts as "cancelled".</summary>
    public void Fail(Exception exception)
    {
        if (exception is OperationCanceledException)
        {
            Complete(Cancelled);
            return;
        }

        _status = Failed;
        _activity?.SetTag("operation.status", Failed);
        ComicTelemetry.SetError(_activity, exception);
    }

    /// <summary>Runs <paramref name="body"/> in a new operation; <paramref name="describe"/> sets tags and status from the result.</summary>
    public static async Task<T> TraceAsync<T>(string operation, Func<OperationScope, Task<T>> body, Action<OperationScope, T>? describe = null, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        using var scope = Start(operation, path);
        try
        {
            var result = await body(scope).ConfigureAwait(false);
            describe?.Invoke(scope, result);
            return result;
        }
        catch (Exception ex)
        {
            scope.Fail(ex);
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_status is null)
        {
            Complete(Ok);
        }

        var tags = new TagList { { "operation", _operation }, { "status", _status } };
        ComicTelemetry.Operations.Add(1, tags);
        ComicTelemetry.OperationDuration.Record(Stopwatch.GetElapsedTime(_started).TotalSeconds, tags);
        _activity?.Dispose();
    }
}
