using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Identifiers;
using ComicBaeqqer.Tagging.Projects;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Volumes;
using ComicBaeqqer.Web.Components.Dialogs;
using ComicBaeqqer.Web.Dialogs;
using ComicBaeqqer.Web.Services;
using ComicBaeqqer.Web.Services.Projects;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;

namespace ComicBaeqqer.Web.Components.Shell;

/// <summary>Builds the menu contents (plan 08 section 8.2) from the action catalogue. Pure; no I/O.</summary>
public static class ContextMenuBuilder
{
    /// <summary>Header text naming the target: "name.cbz" for one file, "5 Dateien" otherwise.</summary>
    public static string FileHeader(IReadOnlyList<FileEntry> selection) =>
        selection.Count == 1 ? selection[0].Name : $"{selection.Count} Dateien";

    /// <summary>
    /// Menu of a file row/tile: bold "Öffnen im Editor", one sub menu per catalogue group (symbol, name, shortcut; unavailable entries greyed
    /// with their reason), dangerous actions last in red with a confirmation.
    /// </summary>
    public static IReadOnlyList<ContextMenuItem> FileItems(IActionCatalog catalog, ActionContext context, Func<Task> openInEditor)
    {
        var items = new List<ContextMenuItem>
        {
            new()
            {
                Id = "open-in-editor",
                Label = "Öffnen im Editor",
                Icon = Icons.Material.Filled.Edit,
                Bold = true,
                Enabled = context.Count > 0,
                Reason = context.Count > 0 ? null : "Keine Datei ausgewählt.",
                Execute = openInEditor,
            },
            ContextMenuItem.Separator,
        };

        var dangerous = new List<ContextMenuItem>();
        foreach (var group in ActionGroups.Ordered)
        {
            var children = new List<ContextMenuItem>();
            foreach (var action in catalog.InGroup(group))
            {
                if (HiddenOutsideProject(action, context))
                {
                    continue;
                }

                var item = ActionItem(catalog, action, context);
                if (action.Dangerous)
                {
                    dangerous.Add(item with { Confirm = ConfirmText(action, context) });
                }
                else
                {
                    children.Add(item);
                }
            }

            if (children.Count > 0)
            {
                items.Add(new ContextMenuItem
                {
                    Id = "group-" + (int)group,
                    Label = ActionGroups.NameOf(group),
                    Icon = ActionGroups.IconOf(group),
                    Children = children,
                });
            }
        }

        if (dangerous.Count > 0)
        {
            items.Add(ContextMenuItem.Separator);
            items.AddRange(dangerous);
        }

        return items;
    }

    private static bool HiddenOutsideProject(ActionDescriptor action, ActionContext context) =>
        context.ProjectId is null && action.Id is "remove-from-project" or "show-in-explorer";

    private static string ConfirmText(ActionDescriptor action, ActionContext context) => action.Id switch
    {
        "remove-tags" => context.Count == 1
            ? "Die Tags der ausgewählten Datei werden entfernt. Fortfahren?"
            : $"Die Tags von {context.Count} Dateien werden entfernt. Fortfahren?",
        "clean-images" => "Die Bildbereinigung für die Auswahl wird geöffnet. Fortfahren?",
        _ => $"„{action.Name}“ für {(context.Count == 1 ? "die ausgewählte Datei" : context.Count + " Dateien")} ausführen?",
    };

    private static ContextMenuItem ActionItem(IActionCatalog catalog, ActionDescriptor action, ActionContext context)
    {
        var availability = action.Availability(context);
        return new ContextMenuItem
        {
            Id = action.Id,
            Label = action.Name,
            Icon = action.Icon,
            Shortcut = action.Shortcut,
            Danger = action.Dangerous,
            Enabled = availability.Enabled,
            Reason = availability.Reason,
            Execute = () => catalog.ExecuteAsync(action.Id),
        };
    }

    /// <summary>Entries of a folder menu (tree and list); <paramref name="ops"/> executes them.</summary>
    public static IReadOnlyList<ContextMenuItem> FolderItems(FolderMenuActions ops, FileLocation folder, ActionContext context)
    {
        var writeBlock = ops.WriteBlockReason(folder);
        var keyBlock = context.ComicVineKeySet ? null : "Kein Comic-Vine-Schlüssel eingerichtet.";
        var projectBlock = ops.ProjectsAvailable ? null : "Projekte sind nicht verfügbar.";

        ContextMenuItem Entry(string id, string label, string icon, Func<Task> run, string? block = null, bool danger = false) => new()
        {
            Id = id,
            Label = label,
            Icon = icon,
            Enabled = block is null,
            Reason = block,
            Danger = danger,
            Execute = run,
        };

        return
        [
            new ContextMenuItem { Id = "folder-open", Label = "Öffnen", Icon = Icons.Material.Filled.FolderOpen, Bold = true, Execute = () => ops.OpenAsync(folder) },
            Entry("folder-open-sub", "Mit Unterordnern anzeigen", Icons.Material.Filled.AccountTree, () => ops.OpenWithSubfoldersAsync(folder)),
            ContextMenuItem.Separator,
            Entry("folder-new", "Neuer Ordner …", Icons.Material.Filled.CreateNewFolder, () => ops.NewFolderAsync(folder), writeBlock),
            Entry("folder-rename", "Umbenennen …", Icons.Material.Filled.DriveFileRenameOutline, () => ops.RenameAsync(folder), ops.FolderBlockReason(folder)) with { Shortcut = "F2" },
            Entry("folder-move", "Verschieben nach …", Icons.Material.Filled.DriveFileMove, () => ops.MoveAsync(folder), ops.FolderBlockReason(folder)),
            ContextMenuItem.Separator,
            Entry("folder-add-project", "Ordner zu Projekt hinzufügen", Icons.Material.Filled.PlaylistAdd, () => ops.AddToProjectAsync(folder, false), projectBlock),
            Entry("folder-add-project-sub", "Ordner mit Unterordnern zu Projekt hinzufügen", Icons.Material.Filled.PlaylistAddCheck, () => ops.AddToProjectAsync(folder, true), projectBlock),
            ContextMenuItem.Separator,
            .. (ops.IsDownloadArea(folder)
                ? new[]
                {
                    Entry("folder-to-library", "Serie fertig: in Bibliothek verschieben", Icons.Material.Filled.MoveToInbox, () => ops.MoveToLibraryAsync(folder), ops.LibraryBlockReason(folder)),
                    ContextMenuItem.Separator,
                }
                : []),
            Entry("folder-sort", "Inhalt in Ordner einsortieren …", Icons.Material.Filled.CreateNewFolder, () => ops.SortIntoFoldersAsync(folder), writeBlock),
            Entry("folder-auto-tag", "Auto-Tag für den Ordner", Icons.Material.Filled.AutoFixHigh, () => ops.AutoTagAsync(folder), writeBlock ?? keyBlock),
            Entry("folder-clean-images", "Bildbereinigung für den Ordner", Icons.Material.Filled.CleaningServices, () => ops.CleanImagesAsync(folder), writeBlock),
            Entry("folder-duplicates", "Dubletten im Ordner suchen", Icons.Material.Filled.FileCopy, () => ops.DuplicatesAsync(folder)),
            Entry("folder-quality", "Qualitäts-Dashboard für den Ordner", Icons.Material.Filled.Star, () => ops.QualityAsync(folder)),
            Entry("folder-gaps", "Lücken-Report für den Ordner", Icons.Material.Filled.Rule, () => ops.GapsAsync(folder)),
            ContextMenuItem.Separator,
            Entry("folder-remember-volume", "Volume-ID für den Ordner merken …", Icons.Material.Filled.Bookmark, () => ops.RememberVolumeAsync(folder), ops.VolumeStoreAvailable ? null : "Nicht verfügbar."),
            Entry("folder-copy-path", "Pfad kopieren", Icons.Material.Filled.Link, () => ops.CopyPathAsync(folder)),
        ];
    }

    /// <summary>Entries of a project in the projects panel.</summary>
    public static IReadOnlyList<ContextMenuItem> ProjectItems(Project project, ProjectMenuHandlers handlers)
    {
        var smart = project.Kind == ProjectKind.Smart;
        var items = new List<ContextMenuItem>
        {
            new() { Id = "project-open", Label = "Öffnen", Icon = Icons.Material.Filled.FolderOpen, Bold = true, Execute = () => handlers.Open(project) },
            new() { Id = "project-rename", Label = "Umbenennen …", Icon = Icons.Material.Filled.Edit, Execute = () => handlers.Rename(project) },
            new() { Id = "project-duplicate", Label = "Duplizieren …", Icon = Icons.Material.Filled.ContentCopy, Execute = () => handlers.Duplicate(project) },
        };
        if (smart)
        {
            items.Add(new ContextMenuItem { Id = "project-convert", Label = "In normales Projekt umwandeln", Icon = Icons.Material.Filled.Transform, Execute = () => handlers.Convert(project) });
        }

        items.Add(new ContextMenuItem { Id = "project-export-csv", Label = "CSV exportieren", Icon = Icons.Material.Filled.Download, Execute = () => handlers.ExportCsv(project) });
        items.Add(ContextMenuItem.Separator);
        items.Add(new ContextMenuItem
        {
            Id = "project-delete",
            Label = "Löschen",
            Icon = Icons.Material.Filled.Delete,
            Danger = true,
            Confirm = $"Das Projekt „{project.Name}“ mit {project.ItemCount} Einträgen wird gelöscht. Die Dateien selbst bleiben unverändert.",
            Execute = () => handlers.Delete(project),
        });
        return items;
    }
}

/// <summary>Callbacks of the project menu (implemented by the projects panel, which owns its form and dialogs).</summary>
/// <param name="Open">Opens the project page.</param>
/// <param name="Rename">Starts renaming.</param>
/// <param name="Duplicate">Starts duplicating.</param>
/// <param name="Convert">Converts a smart project to a normal one.</param>
/// <param name="ExportCsv">Exports the project as CSV.</param>
/// <param name="Delete">Deletes the project.</param>
public sealed record ProjectMenuHandlers(
    Func<Project, Task> Open,
    Func<Project, Task> Rename,
    Func<Project, Task> Duplicate,
    Func<Project, Task> Convert,
    Func<Project, Task> ExportCsv,
    Func<Project, Task> Delete);

/// <summary>Executes the folder menu entries (plan 08 section 8.2). Scoped; created per circuit.</summary>
public sealed class FolderMenuActions
{
    private readonly IWorkspace _workspace;
    private readonly IFileBrowserService _browser;
    private readonly NavigationManager _nav;
    private readonly IServiceProvider _services;

    /// <summary>Creates the actions.</summary>
    public FolderMenuActions(IWorkspace workspace, IFileBrowserService browser, NavigationManager nav, IServiceProvider services)
    {
        _workspace = workspace;
        _browser = browser;
        _nav = nav;
        _services = services;
    }

    private IUiDialogService? Ui => _services.GetService<IUiDialogService>();

    /// <summary>True when the project store is registered.</summary>
    public bool ProjectsAvailable => _services.GetService<IProjectStore>() is not null;

    /// <summary>True when remembered volume ids can be stored.</summary>
    public bool VolumeStoreAvailable => _services.GetService<IVolumeAssignmentStore>() is not null;

    /// <summary>True when the folder is a download folder or lies below one (the "Serie fertig" entry is offered there).</summary>
    public bool IsDownloadArea(FileLocation folder) =>
        _services.GetService<ComicBaeqqer.Tagging.Settings.ISettingsStore>() is { } settings
        && new ComicBaeqqer.Tagging.Settings.LibraryFolderMap(settings.Current.Library).IsInDownloadArea(folder);

    /// <summary>Why the folder cannot be filed into the library (no target folder, read-only share), or null.</summary>
    public string? LibraryBlockReason(FileLocation folder) =>
        _services.GetService<ComicBaeqqer.Tagging.Settings.ISettingsStore>() is { } settings && settings.Current.Library.Targets.Count == 0
            ? "Kein Zielordner festgelegt (Einstellungen › Ablage)."
            : WriteBlockReason(folder);

    /// <summary>Files all comics of the download folder into the library (preview dialog, then a job).</summary>
    public Task MoveToLibraryAsync(FileLocation folder) => _services.GetRequiredService<IWorkspaceActions>().MoveFolderToLibraryAsync(folder);

    /// <summary>Sorts all comics of the folder (with sub folders) into folders by their tags (overview dialog, then a job; plan 14).</summary>
    public Task SortIntoFoldersAsync(FileLocation folder) => _services.GetRequiredService<IWorkspaceActions>().SortFolderIntoFoldersAsync(folder);

    /// <summary>Why files in the folder cannot be written (read-only share), or null.</summary>
    public string? WriteBlockReason(FileLocation folder) =>
        _browser.GetRoots().FirstOrDefault(r => string.Equals(r.Name, folder.RootName, StringComparison.OrdinalIgnoreCase)) is { ReadOnly: true }
            ? "Nur-Lesen-Freigabe."
            : null;

    /// <summary>Why the folder cannot be renamed or moved (share root, configured folder, read-only share, ...), or null.</summary>
    public string? FolderBlockReason(FileLocation folder) =>
        _services.GetService<ComicBaeqqer.Tagging.Folders.IFolderOperationService>() is { } service && service.CheckFolder(folder) is { } blocked
            ? FolderOperationText.Reason(blocked)
            : null;

    /// <summary>Renames the folder (name dialog; F2).</summary>
    public Task RenameAsync(FileLocation folder) => _services.GetRequiredService<IWorkspaceActions>().RenameFolderAsync(folder);

    /// <summary>Moves the folder (folder picker, also into another share).</summary>
    public Task MoveAsync(FileLocation folder) => _services.GetRequiredService<IWorkspaceActions>().MoveFolderAsync(folder);

    /// <summary>Creates a folder inside the folder (name dialog).</summary>
    public Task NewFolderAsync(FileLocation folder) => _services.GetRequiredService<IWorkspaceActions>().NewFolderAsync(folder);

    /// <summary>Opens the folder in the explorer.</summary>
    public Task OpenAsync(FileLocation folder) => Go(ExplorerUrls.For(folder));

    /// <summary>Opens the folder with "Unterordner einbeziehen" switched on.</summary>
    public Task OpenWithSubfoldersAsync(FileLocation folder) => Go(ExplorerUrls.For(folder) + "?" + ExplorerUrls.SubfoldersQuery);

    /// <summary>Opens the folder with sub folders, selects all files and starts the auto-tag dialog (done by the explorer page).</summary>
    public Task AutoTagAsync(FileLocation folder) => Go(ExplorerUrls.For(folder) + "?" + ExplorerUrls.SubfoldersQuery + "&" + ExplorerUrls.IntentQuery("autotag"));

    /// <summary>Image cleanup scoped to the folder.</summary>
    public Task CleanImagesAsync(FileLocation folder) => Go("/bildbereinigung" + ExplorerUrls.FolderQuery(folder));

    /// <summary>Duplicate finder scoped to the folder.</summary>
    public Task DuplicatesAsync(FileLocation folder) => Go("/dubletten" + ExplorerUrls.FolderQuery(folder));

    /// <summary>Quality dashboard scoped to the folder.</summary>
    public Task QualityAsync(FileLocation folder) => Go("/qualitaet" + ExplorerUrls.FolderQuery(folder));

    /// <summary>Gap report scoped to the folder.</summary>
    public Task GapsAsync(FileLocation folder) => Go("/luecken" + ExplorerUrls.FolderQuery(folder));

    private Task Go(string url)
    {
        _nav.NavigateTo(url);
        return Task.CompletedTask;
    }

    /// <summary>Copies the folder location to the clipboard.</summary>
    public async Task CopyPathAsync(FileLocation folder)
    {
        var text = folder.ToString();
        if (_services.GetService<IJSRuntime>() is { } js)
        {
            try
            {
                await js.InvokeVoidAsync("navigator.clipboard.writeText", text);
                Ui?.Notify("Pfad in die Zwischenablage kopiert.", NotificationLevel.Success);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or TaskCanceledException)
            {
                Ui?.Notify(text, NotificationLevel.Info);
            }
        }
        else
        {
            Ui?.Notify(text, NotificationLevel.Info);
        }
    }

    /// <summary>Adds all comics of the folder (optionally with sub folders) to a project chosen in the "Zu Projekt hinzufügen" dialog.</summary>
    public async Task AddToProjectAsync(FileLocation folder, bool recursive)
    {
        var store = _services.GetService<IProjectStore>();
        var factory = _services.GetService<IFileSetFactory>();
        var dialogs = _services.GetService<IDialogLauncher>();
        if (store is null || factory is null || dialogs is null)
        {
            return;
        }

        var set = factory.CreateFolderSet(folder, recursive);
        try
        {
            await set.LoadAsync(CancellationToken.None);
            var entries = set.Entries.Where(e => e.Location is not null).ToList();
            if (entries.Count == 0)
            {
                Ui?.Notify("Der Ordner enthält keine Comics.", NotificationLevel.Warning);
                return;
            }

            var chosen = await dialogs.ShowAddToProjectAsync(new AddToProjectRequest(entries.Count));
            if (chosen is null)
            {
                return;
            }

            if (chosen.SetAsActiveTarget)
            {
                _workspace.SetTargetProject(chosen.ProjectId);
            }

            var added = await ProjectAddLogic.AddAsync(store, chosen.ProjectId, entries, CancellationToken.None);
            if (added is null)
            {
                return;
            }

            var project = await store.GetProjectAsync(chosen.ProjectId, CancellationToken.None);
            Ui?.Notify(ProjectAddLogic.ResultText(added, project?.Name), ProjectAddLogic.AddedAnything(added) ? NotificationLevel.Success : NotificationLevel.Info);
        }
        finally
        {
            await set.DisposeAsync();
        }
    }

    /// <summary>Asks for Comic Vine volume ids and remembers them for the folder (used by Auto-Tag).</summary>
    public async Task RememberVolumeAsync(FileLocation folder)
    {
        var store = _services.GetService<IVolumeAssignmentStore>();
        var dialogs = _services.GetService<MudBlazor.IDialogService>();
        if (store is null || dialogs is null)
        {
            return;
        }

        var name = folder.RelativePath.Length == 0 ? folder.RootName : folder.Name;
        var reference = await dialogs.ShowAsync<VolumeIdDialog>(
            "Volume-ID für den Ordner merken",
            new DialogParameters<VolumeIdDialog> { { x => x.FolderName, name } },
            new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true, CloseOnEscapeKey = true });
        var result = await reference.Result;
        if (result is not { Canceled: false, Data: string text })
        {
            return;
        }

        var (ids, _) = ComicVineIdParser.ParseList(text, ComicVineIdKind.Volume);
        await store.SetAsync(VolumeAssignmentScope.Folder, VolumeScopeKeys.Folder(folder), ids, CancellationToken.None);
        Ui?.Notify($"Volume-ID für „{name}“ gemerkt.", NotificationLevel.Success);
    }
}
