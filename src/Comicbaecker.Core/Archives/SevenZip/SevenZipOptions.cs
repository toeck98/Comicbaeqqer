namespace Comicbaecker.Core.Archives.SevenZip;

/// <summary>
/// <c>Comicbaecker:Tools:SevenZip</c> admin configuration (docs/plans/01-7zip-integration.md "Konfiguration"). Not editable
/// from the UI (an executable path is an RCE vector, spec 07 §7.3.13).
/// </summary>
public sealed class SevenZipOptions
{
    /// <summary>
    /// Path of the 7-Zip console executable. Windows: <c>C:\Program Files\7-Zip\7z.exe</c> (7-Zip ≥ 19);
    /// Linux: <c>/usr/bin/7zz</c> (official 7-Zip ≥ 21) or <c>/usr/bin/7z</c> (p7zip). Empty = 7-Zip not configured
    /// (RAR/7z/TAR files are shown as "nicht unterstützt – 7-Zip nicht konfiguriert").
    /// </summary>
    public string Path { get; set; } = "";

    /// <summary>Timeout per invocation in seconds (default 120); the user can cancel any time.</summary>
    public int TimeoutSeconds { get; set; } = 120;

    /// <summary>Server-wide limit of parallel 7-Zip processes (default 4, SemaphoreSlim).</summary>
    public int MaxParallelProcesses { get; set; } = 4;

    /// <summary>Extract cache directory; "" = <c>&lt;DataDirectory&gt;/cache/extract</c>.</summary>
    public string ExtractCacheDirectory { get; set; } = "";

    /// <summary>Extract cache size limit in MB (LRU; default 2048).</summary>
    public int ExtractCacheMaxMB { get; set; } = 2048;

    /// <summary>Maximum total uncompressed size of one archive that may be extracted (zip-bomb protection), in MB (default 4096).</summary>
    public int MaxExtractSizeMB { get; set; } = 4096;
}
