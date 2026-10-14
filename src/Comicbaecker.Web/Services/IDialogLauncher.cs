using Comicbaecker.Core.Metadata;
using Comicbaecker.Online.Models;
using Comicbaecker.Web.Components.Dialogs;
using Comicbaecker.Web.Components.Editor;
using Comicbaecker.Web.Components.Projects;
using Comicbaecker.Web.Components.Shell;
using Comicbaecker.Web.Dialogs;
using MudBlazor;

namespace Comicbaecker.Web.Services;

/// <summary>
/// Typed entry point for every dialog (FROZEN shared contract + complete implementation). Callers never use IDialogService
/// for these dialogs directly, so dialog owners and callers stay decoupled. All methods return null when cancelled.
/// </summary>
public interface IDialogLauncher
{
    /// <summary>Series search -> issue selection flow (spec 09 §1–§4; volume/issue id field, plan 05). Owner: web-dialogs-projects.</summary>
    Task<OnlineSearchResult?> ShowOnlineSearchAsync(OnlineSearchRequest request);

    /// <summary>Issue selection (spec 09 §2). Owner: web-dialogs-projects.</summary>
    Task<IssueSelectionResult?> ShowIssueSelectionAsync(IssueSelectionRequest request);

    /// <summary>Match selection (spec 09 §3). Owner: web-dialogs-projects.</summary>
    Task<IssueResult?> ShowMatchSelectionAsync(MatchSelectionRequest request);

    /// <summary>Auto-tag start options incl. search scope (spec 09 §6, plan 05). Owner: web-dialogs-projects.</summary>
    Task<AutoTagStartResult?> ShowAutoTagStartAsync(AutoTagStartRequest request);

    /// <summary>Auto-tag match review (spec 09 §9). Owner: web-dialogs-projects.</summary>
    Task<AutoTagReviewResult?> ShowAutoTagReviewAsync(AutoTagReviewRequest request);

    /// <summary>Rename preview (spec 09 §10). Owner: web-dialogs-projects.</summary>
    Task<RenamePreviewResult?> ShowRenamePreviewAsync(RenamePreviewRequest request);

    /// <summary>Convert/export options (spec 08 §8, plan 01). Owner: web-dialogs-projects.</summary>
    Task<ConvertDialogResult?> ShowConvertAsync(ConvertDialogRequest request);

    /// <summary>"Datei konvertieren?" before writing into RAR/CBR (plan 01). Owner: web-dialogs-projects.</summary>
    Task<ConversionConfirmResult?> ShowConversionConfirmAsync(ConversionConfirmRequest request);

    /// <summary>Template help (spec 09 §13), also used by the bulk editor {x} help. Owner: web-dialogs-projects.</summary>
    Task ShowTemplateHelpAsync();

    /// <summary>Credit editor (spec 08 §7). Owner: web-explorer-editor.</summary>
    Task<Credit?> ShowCreditEditorAsync(CreditEditorRequest request);

    /// <summary>Bulk edit preview (plan 04). Owner: web-dialogs-projects.</summary>
    Task<BulkEditPreviewResult?> ShowBulkEditPreviewAsync(BulkEditPreviewRequest request);

    /// <summary>Target folder picker (plan 02). Owner: web-explorer-editor.</summary>
    Task<FolderPickerResult?> ShowFolderPickerAsync(FolderPickerRequest request);

    /// <summary>"Zu Projekt hinzufügen …" (plan 03). Owner: web-dialogs-projects.</summary>
    Task<AddToProjectResult?> ShowAddToProjectAsync(AddToProjectRequest request);

    /// <summary>"Leseliste importieren …" (plan 03, last feature). Owner: web-dialogs-projects.</summary>
    Task<ImportReadingListResult?> ShowImportReadingListAsync(ImportReadingListRequest request);
}

/// <summary>Default <see cref="IDialogLauncher"/> over MudBlazor (complete, frozen).</summary>
public sealed class DialogLauncher : IDialogLauncher
{
    private static readonly DialogOptions Large = new() { MaxWidth = MaxWidth.ExtraLarge, FullWidth = true, CloseButton = true, CloseOnEscapeKey = true, BackdropClick = false };
    private static readonly DialogOptions Medium = new() { MaxWidth = MaxWidth.Medium, FullWidth = true, CloseButton = true, CloseOnEscapeKey = true, BackdropClick = false };
    private static readonly DialogOptions Small = new() { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true, CloseOnEscapeKey = true, BackdropClick = false };

    private readonly IDialogService _dialogs;

    /// <summary>Creates the launcher.</summary>
    public DialogLauncher(IDialogService dialogs)
    {
        _dialogs = dialogs;
    }

    /// <inheritdoc />
    public Task<OnlineSearchResult?> ShowOnlineSearchAsync(OnlineSearchRequest request) =>
        ShowAsync<SeriesSearchDialog, OnlineSearchRequest, OnlineSearchResult>($"Suche: '{request.SeriesName}' – Serie auswählen", request, Large);

    /// <inheritdoc />
    public Task<IssueSelectionResult?> ShowIssueSelectionAsync(IssueSelectionRequest request) =>
        ShowAsync<IssueSelectionDialog, IssueSelectionRequest, IssueSelectionResult>("Ausgabe auswählen", request, Large);

    /// <inheritdoc />
    public Task<IssueResult?> ShowMatchSelectionAsync(MatchSelectionRequest request) =>
        ShowAsync<MatchSelectionDialog, MatchSelectionRequest, IssueResult>("Treffer auswählen", request, Large);

    /// <inheritdoc />
    public Task<AutoTagStartResult?> ShowAutoTagStartAsync(AutoTagStartRequest request) =>
        ShowAsync<AutoTagStartDialog, AutoTagStartRequest, AutoTagStartResult>("Auto-Tag", request, Medium);

    /// <inheritdoc />
    public Task<AutoTagReviewResult?> ShowAutoTagReviewAsync(AutoTagReviewRequest request) =>
        ShowAsync<AutoTagReviewDialog, AutoTagReviewRequest, AutoTagReviewResult>("Treffer prüfen", request, Large);

    /// <inheritdoc />
    public Task<RenamePreviewResult?> ShowRenamePreviewAsync(RenamePreviewRequest request) =>
        ShowAsync<RenamePreviewDialog, RenamePreviewRequest, RenamePreviewResult>("Archive umbenennen", request, Large);

    /// <inheritdoc />
    public Task<ConvertDialogResult?> ShowConvertAsync(ConvertDialogRequest request) =>
        ShowAsync<ConvertDialog, ConvertDialogRequest, ConvertDialogResult>("Als CBZ exportieren / konvertieren", request, Small);

    /// <inheritdoc />
    public Task<ConversionConfirmResult?> ShowConversionConfirmAsync(ConversionConfirmRequest request) =>
        ShowAsync<ConversionConfirmDialog, ConversionConfirmRequest, ConversionConfirmResult>("Datei konvertieren?", request, Small);

    /// <inheritdoc />
    public async Task ShowTemplateHelpAsync() =>
        await _dialogs.ShowAsync<TemplateHelpDialog>("Hilfe zu Vorlagen und Variablen", Medium).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<Credit?> ShowCreditEditorAsync(CreditEditorRequest request) =>
        ShowAsync<CreditEditorDialog, CreditEditorRequest, Credit>(request.Title, request, Small);

    /// <inheritdoc />
    public Task<BulkEditPreviewResult?> ShowBulkEditPreviewAsync(BulkEditPreviewRequest request) =>
        ShowAsync<BulkEditPreviewDialog, BulkEditPreviewRequest, BulkEditPreviewResult>("Vorschau Massenbearbeitung", request, Large);

    /// <inheritdoc />
    public Task<FolderPickerResult?> ShowFolderPickerAsync(FolderPickerRequest request) =>
        ShowAsync<FolderPickerDialog, FolderPickerRequest, FolderPickerResult>(request.Title, request, Medium);

    /// <inheritdoc />
    public Task<AddToProjectResult?> ShowAddToProjectAsync(AddToProjectRequest request) =>
        ShowAsync<AddToProjectDialog, AddToProjectRequest, AddToProjectResult>("Zu Projekt hinzufügen", request, Small);

    /// <inheritdoc />
    public Task<ImportReadingListResult?> ShowImportReadingListAsync(ImportReadingListRequest request) =>
        ShowAsync<ImportReadingListDialog, ImportReadingListRequest, ImportReadingListResult>("Leseliste importieren", request, Large);

    private async Task<TResult?> ShowAsync<TDialog, TRequest, TResult>(string title, TRequest request, DialogOptions options)
        where TDialog : Microsoft.AspNetCore.Components.IComponent
        where TResult : class
    {
        var parameters = new DialogParameters { ["Request"] = request };
        var reference = await _dialogs.ShowAsync<TDialog>(title, parameters, options).ConfigureAwait(false);
        var result = await reference.Result.ConfigureAwait(false);
        return result is { Canceled: false, Data: TResult data } ? data : null;
    }
}
