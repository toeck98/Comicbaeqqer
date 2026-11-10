using ComicBaeqqer.FakeComicVine;

// Usage:
//   dotnet run --project tools/ComicBaeqqer.FakeComicVine                      start the fake server (default http://127.0.0.1:5190)
//   dotnet run --project tools/ComicBaeqqer.FakeComicVine -- --urls http://127.0.0.1:5200
//   dotnet run --project tools/ComicBaeqqer.FakeComicVine -- samples <directory>   write the matching sample CBZ archives
if (args.Length >= 1 && string.Equals(args[0], "samples", StringComparison.OrdinalIgnoreCase))
{
    var directory = args.Length >= 2 ? args[1] : Path.Combine(Directory.GetCurrentDirectory(), "samples");
    foreach (var file in SampleArchives.Generate(directory))
    {
        Console.WriteLine(file);
    }

    return;
}

var app = FakeComicVineServer.Create(args);
await app.RunAsync();
