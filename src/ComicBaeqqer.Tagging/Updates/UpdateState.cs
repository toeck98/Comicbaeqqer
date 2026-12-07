namespace ComicBaeqqer.Tagging.Updates;

/// <summary>
/// Content of <c>&lt;DataDirectory&gt;/update-state.json</c> (plan 16 16.2 step 6): written when <c>current</c> is switched, confirmed by the
/// started new version. A small start check of the service (<c>ExecStartPre</c> script or wrapper, docs/HOSTING.md) switches <c>current</c> back
/// to <see cref="PreviousVersion"/> when the start stays unconfirmed three times. The file uses camelCase names so that scripts can read it.
/// </summary>
/// <param name="PreviousVersion">Version that was active before the switch; null when none was.</param>
/// <param name="TargetVersion">Version that <c>current</c> was switched to.</param>
/// <param name="SwitchedAtUtc">Time of the switch (UTC).</param>
/// <param name="Confirmed">The target started successfully (or the switch was settled by the start check); false until then.</param>
/// <param name="FailedAttempts">Starts without confirmation (counted by the start check before every start).</param>
/// <param name="ConfirmedAtUtc">Time of the confirmation (UTC).</param>
/// <param name="SettingsSchemaVersion">Settings schema the confirmed version reached; null until confirmed.</param>
/// <param name="DbSchemaVersion">Database schema the confirmed version reached; null until confirmed.</param>
/// <param name="RolledBack">The start check switched back to <see cref="PreviousVersion"/> because <see cref="TargetVersion"/> never confirmed.</param>
public sealed record UpdateState(
    string? PreviousVersion,
    string TargetVersion,
    DateTimeOffset SwitchedAtUtc,
    bool Confirmed,
    int FailedAttempts,
    DateTimeOffset? ConfirmedAtUtc = null,
    int? SettingsSchemaVersion = null,
    int? DbSchemaVersion = null,
    bool RolledBack = false);
