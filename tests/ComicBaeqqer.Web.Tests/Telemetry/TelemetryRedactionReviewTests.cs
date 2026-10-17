using ComicBaeqqer.Core.Diagnostics;
using ComicBaeqqer.Web.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;

namespace ComicBaeqqer.Web.Tests.Telemetry;

/// <summary>R9 regression tests: log messages and exceptions must not leak secrets or absolute paths into telemetry.</summary>
public sealed class TelemetryRedactionReviewTests : IDisposable
{
    private readonly string _dir = TelemetryTestHelper.NewTempDir();

    public void Dispose()
    {
        ComicTelemetry.ResetForTests();
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    [Theory]
    [InlineData(@"Opened D:\Comics\Marvel\X-Men 001.cbz ok", "X-Men 001.cbz", @"D:\Comics")]
    [InlineData(@"Opened \\nas\share\Comics\a.cbz ok", "a.cbz", "nas")]
    [InlineData("Opened /mnt/comics/Marvel/a.cbz.", "a.cbz", "/mnt")]
    [InlineData("GET https://comicvine.gamespot.com/api/issues/?api_key=SECRET123&format=json", "format=json", "SECRET123")]
    [InlineData("failed with api_key=SECRET123 now", "failed", "SECRET123")]
    [InlineData("Authorization: Bearer abcdefghijklmnop", "Authorization", "abcdefghijklmnop")]
    public void RedactText_removes_secrets_and_absolute_paths(string input, string keep, string gone)
    {
        var result = TelemetryRedactor.RedactText(input);

        Assert.Contains(keep, result, StringComparison.Ordinal);
        Assert.DoesNotContain(gone, result, StringComparison.Ordinal);
    }

    [Fact]
    public void RedactText_keeps_urls_and_plain_text_and_hashes_with_file_names_off()
    {
        Assert.Equal("Server started on https://localhost:5001/api/x", TelemetryRedactor.RedactText("Server started on https://localhost:5001/api/x"));

        ComicTelemetry.IncludeFileNames = false;
        var result = TelemetryRedactor.RedactText(@"Opened D:\Comics\Secret Title.cbz");

        Assert.DoesNotContain("Secret", result, StringComparison.Ordinal);
        Assert.Contains("file-", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Logged_messages_attributes_and_exceptions_are_redacted_in_the_local_files()
    {
        var plan = TelemetryTestHelper.Plan(("Local:Directory", _dir));
        var store = new TelemetryFileStore(plan.LocalDirectory, 0, 0);
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddOpenTelemetry(o => TelemetryPipeline.ConfigureLogging(o, plan, new ExportFailureTracker(), store, TelemetryPipeline.CreateResource(plan, "Test"))));
        using (var sp = services.BuildServiceProvider())
        {
            var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("x");
            logger.LogWarning(new IOException(@"cannot read E:\Secret\Root\file.cbz?api_key=KEY999"), "Request https://x.test/?api_key=KEY999 for {Path}", @"E:\Secret\Root\file.cbz");
        }

        var text = string.Join("\n", Directory.GetFiles(_dir, "logs-*.jsonl").SelectMany(TelemetryTestHelper.ReadLines));

        Assert.Contains("file.cbz", text, StringComparison.Ordinal);
        Assert.Contains("exception.type", text, StringComparison.Ordinal);
        Assert.DoesNotContain("KEY999", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain(@"E:\\", text, StringComparison.Ordinal);
    }
}
