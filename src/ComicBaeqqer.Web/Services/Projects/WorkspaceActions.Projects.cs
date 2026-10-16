using ComicBaeqqer.Tagging.Projects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ComicBaeqqer.Web.Services;

/// <summary>"Zu Projekt hinzufügen" part of the workspace actions (module web-dialogs-projects, plan 03 "Dateien hinzufügen").</summary>
public sealed partial class WorkspaceActions
{
    /// <inheritdoc />
    public async Task AddToProjectAsync(bool useActiveTarget)
    {
        var selection = Workspace.Selection;
        var locations = ProjectAddLogic.LocationsOf(selection);
        if (locations.Count == 0)
        {
            Ui.Notify("Keine Dateien ausgewählt.", NotificationLevel.Warning);
            return;
        }

        var store = Services.GetRequiredService<IProjectStore>();
        Guid projectId;
        if (useActiveTarget && Workspace.TargetProjectId is { } target)
        {
            projectId = target; // Ctrl+P: straight into the active target project, no dialog
        }
        else
        {
            var result = await Dialogs.ShowAddToProjectAsync(new Dialogs.AddToProjectRequest(locations.Count)).ConfigureAwait(false);
            if (result is null)
            {
                return;
            }

            projectId = result.ProjectId;
            if (result.SetAsActiveTarget)
            {
                Workspace.SetTargetProject(projectId);
            }
        }

        try
        {
            var added = await ProjectAddLogic.AddAsync(store, projectId, selection, CancellationToken.None).ConfigureAwait(false);
            if (added is null)
            {
                return;
            }

            var project = await store.GetProjectAsync(projectId, CancellationToken.None).ConfigureAwait(false);
            Ui.Notify(ProjectAddLogic.ResultText(added, project?.Name), ProjectAddLogic.AddedAnything(added) ? NotificationLevel.Success : NotificationLevel.Info);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Services.GetService<ILoggerFactory>()?.CreateLogger<WorkspaceActions>().LogWarning(ex, "Adding files to project {ProjectId} failed", projectId);
            await Ui.ShowErrorAsync("Zu Projekt hinzufügen", "Die Dateien konnten nicht hinzugefügt werden: " + ex.Message).ConfigureAwait(false);
        }
    }
}
