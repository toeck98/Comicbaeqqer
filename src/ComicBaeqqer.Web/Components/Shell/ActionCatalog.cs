using ComicBaeqqer.Core.Archives.SevenZip;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Web.Components.Editor;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Services.Projects;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace ComicBaeqqer.Web.Components.Shell;

/// <summary>Groups of the action catalogue in display order (plan 08 section 8.1).</summary>
public enum ActionGroup
{
    /// <summary>"Datei".</summary>
    File,

    /// <summary>"Online".</summary>
    Online,

    /// <summary>"Tags".</summary>
    Tags,

    /// <summary>"Seiten und Cover".</summary>
    PagesAndCover,

    /// <summary>"Projekt".</summary>
    Project,

    /// <summary>"Prüfen".</summary>
    Check,
}

/// <summary>What an action applies to.</summary>
public enum ActionScope
{
    /// <summary>Exactly one file.</summary>
    SingleFile,

    /// <summary>One or more files (the selection).</summary>
    Selection,

    /// <summary>A folder (or the selection when there is one).</summary>
    Folder,

    /// <summary>A project (only inside a project view).</summary>
    Project,
}

/// <summary>Whether an action can run right now; <see cref="Reason"/> (German) explains why not.</summary>
/// <param name="Enabled">True when the action can run.</param>
/// <param name="Reason">Why it cannot run (null when enabled).</param>
public sealed record ActionAvailability(bool Enabled, string? Reason = null)
{
    /// <summary>Available.</summary>
    public static ActionAvailability Yes { get; } = new(true);

    /// <summary>Not available because of <paramref name="reason"/>.</summary>
    public static ActionAvailability No(string reason) => new(false, reason);
}

/// <summary>Snapshot of everything availability rules look at.</summary>
/// <param name="Selection">Selected files in list order.</param>
/// <param name="Roots">Configured shares (read-only flags).</param>
/// <param name="ComicVineKeySet">True when a Comic Vine API key is configured.</param>
/// <param name="SevenZipAvailable">True when 7-Zip is available.</param>
/// <param name="ProjectId">Id of the active project view (null in the explorer).</param>
public sealed record ActionContext(
    IReadOnlyList<FileEntry> Selection,
    IReadOnlyList<FileRoot> Roots,
    bool ComicVineKeySet,
    bool SevenZipAvailable,
    Guid? ProjectId)
{
    /// <summary>Number of selected files.</summary>
    public int Count => Selection.Count;
}

/// <summary>One action of the catalogue (single source for toolbar, context menu, palette and shortcut help).</summary>
/// <param name="Id">Stable id (kebab-case).</param>
/// <param name="Name">German display name.</param>
/// <param name="Icon">MudBlazor icon (SVG path string).</param>
/// <param name="Group">Group in the toolbar.</param>
/// <param name="Scope">What it applies to.</param>
/// <param name="Shortcut">Key combination text (null = none).</param>
/// <param name="Dangerous">True when the action removes data (the action itself asks for confirmation).</param>
/// <param name="Availability">Availability rule.</param>
/// <param name="ExecuteAsync">Execution (delegates to <see cref="IWorkspaceActions"/> or navigates).</param>
/// <param name="Aliases">Extra search words for the palette.</param>
public sealed record ActionDescriptor(
    string Id,
    string Name,
    string Icon,
    ActionGroup Group,
    ActionScope Scope,
    string? Shortcut,
    bool Dangerous,
    Func<ActionContext, ActionAvailability> Availability,
    Func<ActionContext, Task> ExecuteAsync,
    params string[] Aliases);

/// <summary>Single source of all user actions (plan 08 section 8.1). Scoped.</summary>
public interface IActionCatalog
{
    /// <summary>All actions in group order.</summary>
    IReadOnlyList<ActionDescriptor> All { get; }

    /// <summary>The action with the given id (null if unknown).</summary>
    ActionDescriptor? Find(string id);

    /// <summary>Actions of one group.</summary>
    IReadOnlyList<ActionDescriptor> InGroup(ActionGroup group);

    /// <summary>Snapshot of the current workspace/settings state.</summary>
    ActionContext CreateContext();

    /// <summary>Availability of an action in the current state.</summary>
    ActionAvailability Check(ActionDescriptor action);

    /// <summary>Runs an action when available (otherwise shows the reason); errors are reported, never thrown.</summary>
    Task ExecuteAsync(string id);
}

/// <summary>German group names and icons.</summary>
public static class ActionGroups
{
    /// <summary>All groups in display order.</summary>
    public static IReadOnlyList<ActionGroup> Ordered { get; } = [ActionGroup.File, ActionGroup.Online, ActionGroup.Tags, ActionGroup.PagesAndCover, ActionGroup.Project, ActionGroup.Check];

    /// <summary>German name.</summary>
    public static string NameOf(ActionGroup group) => group switch
    {
        ActionGroup.File => "Datei",
        ActionGroup.Online => "Online",
        ActionGroup.Tags => "Tags",
        ActionGroup.PagesAndCover => "Seiten und Cover",
        ActionGroup.Project => "Projekt",
        _ => "Prüfen",
    };

    /// <summary>Icon.</summary>
    public static string IconOf(ActionGroup group) => group switch
    {
        ActionGroup.File => Icons.Material.Filled.Folder,
        ActionGroup.Online => Icons.Material.Filled.Cloud,
        ActionGroup.Tags => Icons.Material.Filled.LocalOffer,
        ActionGroup.PagesAndCover => Icons.Material.Filled.Image,
        ActionGroup.Project => Icons.Material.Filled.Assignment,
        _ => Icons.Material.Filled.FactCheck,
    };
}

/// <summary>Lets the catalogue ask the editor to show a tab (set by the keyboard host, which owns the JS module).</summary>
public sealed class EditorJumpBridge
{
    /// <summary>Jumps to a field (test id, may be null) on a tab; null = editor not available.</summary>
    public Func<string?, string, Task>? Jump { get; set; }
}

/// <summary>Default <see cref="IActionCatalog"/> (module web-explorer-editor).</summary>
public sealed class ActionCatalog : IActionCatalog
{
    private const string NoSelection = "Keine Datei ausgewählt.";
    private const string NoKey = "Kein Comic-Vine-Schlüssel eingerichtet.";
    private const string NoSevenZip = "7-Zip ist nicht verfügbar.";

    private static readonly string[] ZipExtensions = [".cbz", ".zip"];

    private readonly IWorkspace _workspace;
    private readonly IWorkspaceActions _actions;
    private readonly IFileBrowserService _browser;
    private readonly ISettingsStore _settings;
    private readonly NavigationManager _nav;
    private readonly IServiceProvider _services;
    private readonly IReadOnlyList<ActionDescriptor> _built;
    private IReadOnlyList<ActionDescriptor> _all;
    private KeyboardSettings? _allFor;
    private bool _allReady;

    /// <summary>Creates the catalogue.</summary>
    public ActionCatalog(IWorkspace workspace, IWorkspaceActions actions, IFileBrowserService browser, ISettingsStore settings, NavigationManager nav, IServiceProvider services)
    {
        _workspace = workspace;
        _actions = actions;
        _browser = browser;
        _settings = settings;
        _nav = nav;
        _services = services;
        _built = Build();
        _all = _built;
    }

    /// <inheritdoc />
    public IReadOnlyList<ActionDescriptor> All
    {
        get
        {
            // the displayed shortcuts follow the configured bindings (plan 15 15.8); rebuilt when the settings snapshot changes
            var keyboard = _settings.Current?.Keyboard;
            if (!_allReady || !ReferenceEquals(keyboard, _allFor))
            {
                var map = ShortcutMap.From(keyboard, _built.Select(a => a.Id));
                _all = [.. _built.Select(a => a with { Shortcut = map.DisplayOf(a.Id) })];
                _allFor = keyboard;
                _allReady = true;
            }

            return _all;
        }
    }

    /// <inheritdoc />
    public ActionDescriptor? Find(string id) => All.FirstOrDefault(a => a.Id == id);

    /// <inheritdoc />
    public IReadOnlyList<ActionDescriptor> InGroup(ActionGroup group) => [.. All.Where(a => a.Group == group)];

    /// <inheritdoc />
    public ActionContext CreateContext()
    {
        var sevenZip = _services.GetService<ISevenZipRunner>()?.Status.Available ?? true;
        var key = !string.IsNullOrWhiteSpace(_settings.Current.Sources.ComicVine.ApiKey);
        return new ActionContext(_workspace.Selection, _browser.GetRoots(), key, sevenZip, _workspace.FileSet?.ProjectId);
    }

    /// <inheritdoc />
    public ActionAvailability Check(ActionDescriptor action) => action.Availability(CreateContext());

    /// <inheritdoc />
    public async Task ExecuteAsync(string id)
    {
        var ui = _services.GetService<IUiDialogService>();
        var action = Find(id);
        if (action is null)
        {
            return;
        }

        var context = CreateContext();
        var availability = action.Availability(context);
        if (!availability.Enabled)
        {
            ui?.Notify($"{action.Name}: {availability.Reason}", NotificationLevel.Warning);
            return;
        }

        try
        {
            await action.ExecuteAsync(context);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _services.GetService<ILogger<ActionCatalog>>()?.LogError(ex, "Action {Action} failed", id);
            ui?.Notify("Fehler: " + ex.Message, NotificationLevel.Error);
        }
    }

    /// <summary>Needs at least one selected file.</summary>
    public static ActionAvailability NeedsSelection(ActionContext c) =>
        c.Count == 0 ? ActionAvailability.No(NoSelection) : ActionAvailability.Yes;

    /// <summary>Needs exactly one selected file.</summary>
    public static ActionAvailability NeedsSingle(ActionContext c) => c.Count switch
    {
        0 => ActionAvailability.No(NoSelection),
        1 => ActionAvailability.Yes,
        _ => ActionAvailability.No("Nur für eine einzelne Datei."),
    };

    /// <summary>Needs a selection in which at least one file can be written (read-only shares/archives block).</summary>
    public static ActionAvailability Writable(ActionContext c)
    {
        if (c.Count == 0)
        {
            return ActionAvailability.No(NoSelection);
        }

        string? first = null;
        foreach (var entry in c.Selection)
        {
            var reason = EditorReadOnly.Reason(entry, c.Roots);
            if (reason is null)
            {
                return ActionAvailability.Yes;
            }

            first ??= reason;
        }

        return ActionAvailability.No(first!);
    }

    private static ActionAvailability Then(ActionAvailability a, Func<ActionAvailability> b) => a.Enabled ? b() : a;

    private static ActionAvailability WithKey(ActionContext c, ActionAvailability basic) =>
        Then(basic, () => c.ComicVineKeySet ? ActionAvailability.Yes : ActionAvailability.No(NoKey));

    private static ActionAvailability ConvertRule(ActionContext c) => Then(Writable(c), () =>
    {
        var needsSevenZip = c.Selection.Any(e => e.Location is { } l && !e.IsFolderComic
            && !ZipExtensions.Contains(Path.GetExtension(l.RelativePath), StringComparer.OrdinalIgnoreCase));
        return needsSevenZip && !c.SevenZipAvailable ? ActionAvailability.No(NoSevenZip) : ActionAvailability.Yes;
    });

    private ActionAvailability LibraryConfigured() =>
        _settings.Current.Library.Targets.Count == 0
            ? ActionAvailability.No("Kein Zielordner festgelegt (Einstellungen › Ablage).")
            : ActionAvailability.Yes;

    private ActionAvailability FolderToLibraryRule()
    {
        if (_workspace.FileSet is not { Kind: FileSetKind.Folder, Folder: { } folder })
        {
            return ActionAvailability.No("Nur in einer Ordneransicht.");
        }

        if (!new LibraryFolderMap(_settings.Current.Library).IsInDownloadArea(folder))
        {
            return ActionAvailability.No("Der Ordner liegt nicht in einem Download-Ordner.");
        }

        return LibraryConfigured();
    }

    private Task FolderToLibraryAsync() =>
        _workspace.FileSet is { Kind: FileSetKind.Folder, Folder: { } folder } ? _actions.MoveFolderToLibraryAsync(folder) : Task.CompletedTask;

    private Task Go(string url)
    {
        _nav.NavigateTo(url);
        return Task.CompletedTask;
    }

    private async Task JumpAsync(string? testId, string tab)
    {
        if (_services.GetService<EditorJumpBridge>()?.Jump is { } jump)
        {
            await jump(testId, tab);
        }
    }

    private async Task RemoveFromProjectAsync(ActionContext c)
    {
        var ids = c.Selection.Where(e => e.ProjectItem is not null).Select(e => e.ProjectItem!.ItemId).ToList();
        if (c.ProjectId is { } projectId && ids.Count > 0 && _services.GetService<IProjectStore>() is { } store)
        {
            await store.RemoveItemsAsync(projectId, ids, CancellationToken.None);
            _services.GetService<IUiDialogService>()?.Notify(
                ids.Count == 1 ? "1 Datei aus dem Projekt entfernt (die Datei bleibt erhalten)." : $"{ids.Count} Dateien aus dem Projekt entfernt (die Dateien bleiben erhalten).",
                NotificationLevel.Success);
        }
    }

    // In bulk mode there is no current file: "Speichern" opens "Vorschau & Anwenden" of the bulk editor, like Strg+S does.
    private Task SaveOrBulkApplyAsync() =>
        _workspace.IsBulkMode && _services.GetService<ShortcutHub>() is { BulkApply: { } bulkApply }
            ? bulkApply()
            : _actions.SaveAsync();

    private IReadOnlyList<ActionDescriptor> Build()
    {
        const ActionGroup f = ActionGroup.File;
        const ActionGroup o = ActionGroup.Online;
        const ActionGroup t = ActionGroup.Tags;
        const ActionGroup p = ActionGroup.PagesAndCover;
        const ActionGroup pr = ActionGroup.Project;
        const ActionGroup ch = ActionGroup.Check;
        const ActionScope sel = ActionScope.Selection;
        const ActionScope single = ActionScope.SingleFile;
        return
        [
            new("save", "Speichern", Icons.Material.Filled.Save, f, sel, null, false, Writable, _ => SaveOrBulkApplyAsync(), "Save"),
            new("rename", "Umbenennen", Icons.Material.Filled.DriveFileRenameOutline, f, sel, null, false, Writable, _ => _actions.RenameAsync(), "Rename"),
            new("convert", "Als CBZ exportieren/konvertieren", Icons.Material.Filled.Archive, f, sel, null, false, ConvertRule, _ => _actions.ConvertAsync(), "Convert", "Export", "CBZ"),
            new("move-to-library", "In Bibliothek verschieben", Icons.Material.Filled.DriveFileMove, f, sel, null, false, c => Then(Writable(c), () => LibraryConfigured()), _ => _actions.MoveToLibraryAsync(), "Move to library", "Bibliothek", "Ablage", "Serie fertig"),
            new("sort-into-folders", "In Ordner einsortieren …", Icons.Material.Filled.CreateNewFolder, f, sel, null, false, Writable, _ => _actions.SortIntoFoldersAsync(), "Sort into folders", "Einsortieren", "Ordner nach Tags"),
            new("move-folder-to-library", "Serie fertig: Ordner in Bibliothek verschieben", Icons.Material.Filled.MoveToInbox, f, ActionScope.Folder, null, false, _ => FolderToLibraryRule(), _ => FolderToLibraryAsync(), "Move folder to library", "Download-Ordner", "Ablage"),
            new("copy-path", "Pfad kopieren", Icons.Material.Filled.Link, f, sel, null, false, NeedsSelection, _ => _actions.CopyPathAsync(), "Copy path"),
            new("show-in-explorer", "Im Explorer zeigen", Icons.Material.Filled.OpenInNew, f, single, null, false,
                c => Then(NeedsSingle(c), () => c.Selection[0].Location is null ? ActionAvailability.No("Der Speicherort der Datei ist unbekannt.") : ActionAvailability.Yes),
                c => Go(ExplorerUrls.For(ProjectViewLogic.FolderLocation(c.Selection[0].Location!))), "Show in explorer", "Ordner"),

            new("search-online", "Online suchen", Icons.Material.Filled.Search, o, single, null, false, c => WithKey(c, NeedsSingle(c)), _ => _actions.SearchOnlineAsync(false), "Search online", "Comic Vine"),
            new("search-literal", "Wörtliche Suche", Icons.Material.Filled.ManageSearch, o, single, null, false, c => WithKey(c, NeedsSingle(c)), _ => _actions.SearchOnlineAsync(true), "Literal search"),
            new("auto-identify", "Automatisch identifizieren", Icons.Material.Filled.FindInPage, o, single, null, false, c => WithKey(c, NeedsSingle(c)), _ => _actions.AutoIdentifyAsync(), "Identify"),
            new("auto-tag", "Auto-Tag", Icons.Material.Filled.AutoFixHigh, o, sel, null, false, c => WithKey(c, Writable(c)), _ => _actions.AutoTagAsync(), "Autotag"),
            new("set-covers-online", "Cover von Comic Vine einsetzen", Icons.Material.Filled.CloudDownload, o, sel, null, false, c => WithKey(c, Writable(c)), _ => _actions.SetCoversOnlineAsync(), "Cover online"),

            new("parse-filename", "Dateiname parsen", Icons.Material.Filled.TextFields, t, sel, null, false, Writable, _ => _actions.ParseFilenameAsync(false), "Parse filename"),
            new("cbl-transform", "CBL-Transformation", Icons.Material.Filled.Transform, t, sel, null, false, Writable, _ => _actions.ApplyCblTransformAsync(), "CBL"),
            new("copy-tags", "Tags kopieren", Icons.Material.Filled.ContentCopy, t, sel, null, false, Writable, _ => _actions.CopyTagsAsync(), "Copy tags"),
            new("remove-tags", "Tags löschen", Icons.Material.Filled.DeleteSweep, t, sel, null, true, Writable, _ => _actions.RemoveTagsAsync(), "Remove tags", "Delete tags"),
            new("show-history", "Verlauf anzeigen", Icons.Material.Filled.History, t, single, null, false, NeedsSingle, _ => JumpAsync(null, "Verlauf"), "History"),

            new("replace-cover", "Cover austauschen", Icons.Material.Filled.Image, p, sel, null, false, c => Then(NeedsSelection(c), () => Writable(c)), _ => _actions.ReplaceCoverAsync(), "Replace cover"),
            new("edit-pages", "Seiten bearbeiten", Icons.Material.Filled.ViewList, p, single, null, false, NeedsSingle, _ => JumpAsync(null, "Seiten"), "Pages"),
            new("clean-images", "Bilder bereinigen", Icons.Material.Filled.CleaningServices, p, sel, null, true, c => Then(NeedsSelection(c), () => Writable(c)), _ => Go("/bildbereinigung"), "Image cleanup", "Bildbereinigung"),

            new("add-to-project", "Zu Projekt hinzufügen", Icons.Material.Filled.PlaylistAdd, pr, sel, null, false, NeedsSelection, _ => _actions.AddToProjectAsync(false), "Add to project"),
            new("move-project-to-library", "Projekt in Bibliothek verschieben", Icons.Material.Filled.DriveFileMove, pr, ActionScope.Project, null, false,
                c => c.ProjectId is null ? ActionAvailability.No("Nur in einer Projektansicht.") : LibraryConfigured(), _ => _actions.MoveProjectToLibraryAsync(), "Move project to library", "Bibliothek"),
            new("sort-project-into-folders", "Projekt in Ordner einsortieren …", Icons.Material.Filled.CreateNewFolder, pr, ActionScope.Project, null, false,
                c => c.ProjectId is null ? ActionAvailability.No("Nur in einer Projektansicht.") : ActionAvailability.Yes, _ => _actions.SortProjectIntoFoldersAsync(), "Sort project into folders", "Einsortieren"),
            new("remove-from-project", "Aus Projekt entfernen", Icons.Material.Filled.PlaylistRemove, pr, ActionScope.Project, null, false,
                c => c.ProjectId is null
                    ? ActionAvailability.No("Nur in einer Projektansicht.")
                    : Then(NeedsSelection(c), () => c.Selection.Any(e => e.ProjectItem is not null) ? ActionAvailability.Yes : ActionAvailability.No("Die Auswahl enthält keine Projekteinträge.")),
                RemoveFromProjectAsync, "Remove from project"),

            new("find-duplicates", "Dubletten suchen", Icons.Material.Filled.FileCopy, ch, ActionScope.Folder, null, false, _ => ActionAvailability.Yes, _ => Go("/dubletten"), "Duplicates"),
            new("check-quality", "Qualität prüfen", Icons.Material.Filled.Star, ch, ActionScope.Folder, null, false, _ => ActionAvailability.Yes, _ => Go("/qualitaet"), "Quality"),
            new("gap-report", "Lücken-Report", Icons.Material.Filled.Rule, ch, ActionScope.Folder, null, false, _ => ActionAvailability.Yes, _ => Go("/luecken"), "Gaps", "Lücken"),
        ];
    }
}
