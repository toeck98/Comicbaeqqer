using Comicbaecker.Web.Logging;

namespace Comicbaecker.Web.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void LogRingBufferKeepsNewestEntries()
    {
        var buffer = new InMemoryLogBuffer(2);
        for (var i = 0; i < 3; i++)
        {
            buffer.Add(new LogEntry(buffer.NextSequence(), DateTimeOffset.UtcNow, Serilog.Events.LogEventLevel.Information, null, "m" + i, null));
        }

        Assert.Equal(["m1", "m2"], buffer.GetEntries().Select(e => e.Message));
        Assert.True(File.Exists(TestData.PathOf("gui-main-gtin.json")));
    }
}
