using System.Globalization;

namespace ComicBaeqqer.Web.Telemetry;

/// <summary>A warning shown as banner (UI text is German).</summary>
/// <param name="Key">Stable key (used for dismissal).</param>
/// <param name="Text">Banner text.</param>
public sealed record TelemetryNotice(string Key, string Text);

/// <summary>
/// Read model of the telemetry state for the UI (banner and settings tab): effective mode, fallback reason, configuration
/// warnings, export failures and local storage use (plan 10). Contains no secrets.
/// </summary>
public sealed class TelemetryStatus
{
    private readonly TelemetryFileStore? _store;
    private readonly TimeProvider _time;

    /// <summary>Creates the status.</summary>
    public TelemetryStatus(TelemetryPlan plan, ExportFailureTracker failures, TelemetryFileStore? store = null, TimeProvider? time = null)
    {
        Plan = plan;
        Failures = failures;
        _store = store;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Effective plan.</summary>
    public TelemetryPlan Plan { get; }

    /// <summary>Export failure tracker.</summary>
    public ExportFailureTracker Failures { get; }

    /// <summary>Whether telemetry is enabled at all.</summary>
    public bool Enabled => Plan.Enabled;

    /// <summary>Mode in effect.</summary>
    public TelemetryMode EffectiveMode => Plan.EffectiveMode;

    /// <summary>Fallback reason (None when not fallen back).</summary>
    public TelemetryFallbackReason FallbackReason => Plan.Fallback;

    /// <summary>Local directory (path to copy; the server never opens it).</summary>
    public string LocalDirectory => Plan.LocalDirectory;

    /// <summary>Bytes used by local telemetry files.</summary>
    public long LocalBytes => _store?.GetTotalBytes() ?? 0;

    /// <summary>Last local storage error, null when fine.</summary>
    public string? LocalStorageError => _store?.LastError;

    /// <summary>Records dropped by local storage.</summary>
    public long LocalDroppedLines => _store?.DroppedLines ?? 0;

    /// <summary>Number of failed server exports since start.</summary>
    public long ExportFailures => Failures.TotalFailures;

    /// <summary>
    /// Banner warnings in display order: fallback, invalid configuration, unreachable server (after
    /// <c>WarnAfterFailureMinutes</c>), local storage failure.
    /// </summary>
    public IReadOnlyList<TelemetryNotice> GetNotices()
    {
        var notices = new List<TelemetryNotice>();
        if (!Plan.Enabled)
        {
            return notices;
        }

        if (Plan.Fallback != TelemetryFallbackReason.None)
        {
            notices.Add(new TelemetryNotice("fallback", FallbackText()));
        }

        if (Plan.ConfigurationWarnings.Count > 0)
        {
            notices.Add(new TelemetryNotice("config", "Telemetrie: Ungültige Konfiguration, es gelten Standardwerte (" + Plan.ConfigurationWarnings.Count.ToString(CultureInfo.InvariantCulture) + " Hinweis(e), Details im Protokoll und im Tab „Telemetrie“ der Einstellungen)."));
        }

        if (Plan.UsesServer && Failures.IsFailingLongerThan(Plan.WarnAfter))
        {
            var since = Failures.OldestFailingSince;
            var text = "Telemetrie-Server nicht erreichbar" + (since is { } s ? " (seit " + s.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) + " Uhr)" : "") + ". ";
            text += Plan.LocalSignals.Count > 0
                ? "Die Daten werden zusätzlich lokal gespeichert, es geht nichts verloren."
                : "Ohne die Option „AlsoWriteLocal“ gehen die Daten der Ausfallzeit verloren, sobald der Puffer voll ist.";
            notices.Add(new TelemetryNotice("unreachable", text));
        }

        if (LocalStorageError is not null)
        {
            notices.Add(new TelemetryNotice("local-storage", "Telemetrie: Lokales Speichern unter " + Plan.LocalDirectory + " schlägt fehl (" + LocalDroppedLines.ToString(CultureInfo.InvariantCulture) + " Datensätze verworfen). Prüfen Sie Speicherplatz und Rechte."));
        }

        return notices;
    }

    /// <summary>Text of the fallback banner.</summary>
    public string FallbackText()
    {
        var where = " – es wird lokal unter " + Plan.LocalDirectory + " gespeichert.";
        return Plan.Fallback switch
        {
            TelemetryFallbackReason.NoEndpoint => "Telemetrie: Kein Server konfiguriert (ComicBaeqqer:Telemetry:Server:Endpoint)" + where,
            TelemetryFallbackReason.InvalidEndpoint => "Telemetrie: Die Serveradresse ist ungültig (ComicBaeqqer:Telemetry:Server:Endpoint bzw. SignalEndpoints)" + where,
            TelemetryFallbackReason.IncompleteAuthentication => "Telemetrie: Die Anmeldung am Server ist unvollständig (ComicBaeqqer:Telemetry:Server:Authentication)" + where,
            TelemetryFallbackReason.InvalidTls => "Telemetrie: Die TLS-Zertifikate sind nicht lesbar (ComicBaeqqer:Telemetry:Server:Tls)" + where,
            _ => "",
        };
    }

    /// <summary>Current time (for UI relative displays).</summary>
    public DateTimeOffset Now => _time.GetUtcNow();
}
