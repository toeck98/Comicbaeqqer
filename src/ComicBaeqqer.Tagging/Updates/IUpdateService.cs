namespace ComicBaeqqer.Tagging.Updates;

/// <summary>
/// Version information and update check (plan 16 section 16.2, steps U2/U3). This interface is the READ part: it never changes anything on the
/// server. The actions "prepare", "install" and "roll back" and the list of installed releases (steps U4-U8) get their own interface
/// (<c>IUpdateInstaller</c>) so that the user interface only offers them once they exist.
/// <para>Network access: <see cref="GetReleasesAsync"/> and <see cref="CheckNowAsync"/> are explicit requests and query GitHub when
/// the buffer is empty or <c>forceRefresh</c> is set; <see cref="CheckAsync"/> is the automatic check and does not touch the network when
/// <c>General.CheckForNewVersion</c> is off. No method throws because of network problems: they are reported as a message.</para>
/// </summary>
public interface IUpdateService
{
    /// <summary>Installed version, hosting kind and schema versions (no I/O).</summary>
    InstalledVersionInfo GetInstalled();

    /// <summary>
    /// Published (no drafts) releases of the configured repository, newest first; pre-releases only when <c>General.IncludePrereleases</c> is on.
    /// The answer is buffered in memory for 6 hours; <paramref name="forceRefresh"/> bypasses the buffer. Offline or rate limited: the last known
    /// list (possibly empty); the reason is in <see cref="UpdateCheckResult.ErrorMessage"/> of <see cref="CheckNowAsync"/>.
    /// </summary>
    Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(bool forceRefresh, CancellationToken ct);

    /// <summary>
    /// Automatic check: is the newest release newer than the installed version? Honours <c>General.CheckForNewVersion</c> (off: no network,
    /// <see cref="UpdateCheckResult.Disabled"/>) and <c>Ui.DontNotifyAboutThisVersion</c> (<see cref="UpdateCheckResult.IsSkipped"/>).
    /// </summary>
    Task<UpdateCheckResult> CheckAsync(CancellationToken ct);

    /// <summary>
    /// Manual check ("Jetzt nach Updates suchen"): always queries GitHub (bypasses the buffer), also when the automatic check is switched off.
    /// </summary>
    Task<UpdateCheckResult> CheckNowAsync(CancellationToken ct);

    /// <summary>Raised after a query of GitHub finished (successful or not) with the result computed from it. Handlers must not block.</summary>
    event EventHandler<UpdateCheckResult>? Checked;
}
