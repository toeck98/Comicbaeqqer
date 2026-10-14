using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace ComicBaeqqer.Web.Tests;

/// <summary>
/// FROZEN guard for every module: the web host must start with the registered (possibly still stubbed) services and the
/// start page must prerender (HTTP 200). Uses a temporary data directory and no file roots.
/// </summary>
public sealed class HostStartupTests : IDisposable
{
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "cb-web-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("/")]
    [InlineData("/explorer")]
    [InlineData("/settings")]
    [InlineData("/jobs")]
    [InlineData("/log")]
    public async Task PagesRender(string url)
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ComicBaeqqer:DataDirectory", _dataDirectory);
            builder.UseSetting("ComicBaeqqer:Tools:SevenZip:Path", "");
        });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(url, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync(Xunit.TestContext.Current.CancellationToken);
        Assert.Contains("ComicBäqqer", html, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
        catch (IOException)
        {
            // Log files may still be open; best effort.
        }
        catch (UnauthorizedAccessException)
        {
            // best effort
        }
    }
}
