using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Web.Components.Shell;

/// <summary>One entry of a context menu (plan 08 section 8.2): an action, a sub menu, a separator or a caption.</summary>
public sealed record ContextMenuItem
{
    /// <summary>Stable id (action id for catalogue entries).</summary>
    public string Id { get; init; } = "";

    /// <summary>German label.</summary>
    public string Label { get; init; } = "";

    /// <summary>MudBlazor icon (SVG path string) or null.</summary>
    public string? Icon { get; init; }

    /// <summary>Shortcut text shown right-aligned (null = none).</summary>
    public string? Shortcut { get; init; }

    /// <summary>False = greyed out; <see cref="Reason"/> then explains why.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>German reason shown for a disabled entry (tooltip and caption).</summary>
    public string? Reason { get; init; }

    /// <summary>Dangerous entry: shown red and executed only after a confirmation.</summary>
    public bool Danger { get; init; }

    /// <summary>Shown bold (the default action, e.g. "Öffnen im Editor").</summary>
    public bool Bold { get; init; }

    /// <summary>German confirmation text for <see cref="Danger"/> entries (null = generic text).</summary>
    public string? Confirm { get; init; }

    /// <summary>Sub menu entries (null = leaf).</summary>
    public IReadOnlyList<ContextMenuItem>? Children { get; init; }

    /// <summary>Execution of a leaf.</summary>
    public Func<Task>? Execute { get; init; }

    /// <summary>True for a separator line.</summary>
    public bool IsSeparator { get; init; }

    /// <summary>True when the entry has a sub menu.</summary>
    public bool HasChildren => Children is { Count: > 0 };

    /// <summary>True when keyboard navigation may land on the entry.</summary>
    public bool Focusable => !IsSeparator && Enabled;

    /// <summary>A separator line.</summary>
    public static ContextMenuItem Separator { get; } = new() { Id = "-", IsSeparator = true };
}

/// <summary>A context menu to show at a position.</summary>
/// <param name="X">Pointer x (client pixels).</param>
/// <param name="Y">Pointer y (client pixels).</param>
/// <param name="Header">Caption naming the target ("name.cbz" or "5 Dateien"), may be null.</param>
/// <param name="Items">Top level entries.</param>
public sealed record ContextMenuRequest(double X, double Y, string? Header, IReadOnlyList<ContextMenuItem> Items);

/// <summary>What the page script reports: the row kind and key (from <c>data-cb-ctx="kind:key"</c>) and the position.</summary>
/// <param name="Kind">Row kind (e.g. "file", "folder-list", "folder-tree", "project").</param>
/// <param name="Key">Row key.</param>
/// <param name="X">Client x.</param>
/// <param name="Y">Client y.</param>
public sealed record ContextMenuTrigger(string Kind, string Key, double X, double Y);

/// <summary>Opens context menus; list, tree and projects panel register a provider per row kind. Scoped.</summary>
public interface IContextMenuService
{
    /// <summary>The open menu (null = none).</summary>
    ContextMenuRequest? Current { get; }

    /// <summary>Raised when the menu opens or closes.</summary>
    event Action? Changed;

    /// <summary>Shows a menu.</summary>
    void Open(ContextMenuRequest request);

    /// <summary>Closes the menu.</summary>
    void Close();

    /// <summary>Registers the menu builder of a row kind (dispose to remove).</summary>
    IDisposable RegisterProvider(string kind, Func<ContextMenuTrigger, Task<ContextMenuRequest?>> provider);

    /// <summary>Called by the page script (right click, Menu key, long press): builds and opens the menu; false = nothing to show.</summary>
    Task<bool> RequestAsync(ContextMenuTrigger trigger);
}

/// <summary>Default <see cref="IContextMenuService"/>.</summary>
public sealed class ContextMenuService : IContextMenuService
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Func<ContextMenuTrigger, Task<ContextMenuRequest?>>> _providers = new(StringComparer.Ordinal);
    private readonly ILogger<ContextMenuService>? _logger;

    /// <summary>Creates the service.</summary>
    public ContextMenuService(ILogger<ContextMenuService>? logger = null) => _logger = logger;

    /// <inheritdoc />
    public ContextMenuRequest? Current { get; private set; }

    /// <inheritdoc />
    public event Action? Changed;

    /// <inheritdoc />
    public void Open(ContextMenuRequest request)
    {
        Current = request.Items.Count == 0 ? null : request;
        Changed?.Invoke();
    }

    /// <inheritdoc />
    public void Close()
    {
        if (Current is null)
        {
            return;
        }

        Current = null;
        Changed?.Invoke();
    }

    /// <inheritdoc />
    public IDisposable RegisterProvider(string kind, Func<ContextMenuTrigger, Task<ContextMenuRequest?>> provider)
    {
        lock (_gate)
        {
            _providers[kind] = provider;
        }

        return new Registration(this, kind, provider);
    }

    /// <inheritdoc />
    public async Task<bool> RequestAsync(ContextMenuTrigger trigger)
    {
        Func<ContextMenuTrigger, Task<ContextMenuRequest?>>? provider;
        lock (_gate)
        {
            _providers.TryGetValue(trigger.Kind, out provider);
        }

        if (provider is null)
        {
            return false;
        }

        try
        {
            var request = await provider(trigger);
            if (request is null || request.Items.Count == 0)
            {
                return false;
            }

            Open(request);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "Building the context menu for {Kind} failed", trigger.Kind);
            return false;
        }
    }

    private sealed class Registration(ContextMenuService owner, string kind, Func<ContextMenuTrigger, Task<ContextMenuRequest?>> provider) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._gate)
            {
                // a newer registration of the same kind stays
                if (owner._providers.TryGetValue(kind, out var current) && current == provider)
                {
                    owner._providers.Remove(kind);
                }
            }
        }
    }
}
