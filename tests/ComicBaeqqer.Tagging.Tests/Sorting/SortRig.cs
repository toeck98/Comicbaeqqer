using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Tagging.History;
using ComicBaeqqer.Tagging.Library;
using ComicBaeqqer.Tagging.Settings;
using ComicBaeqqer.Tagging.Sorting;
using ComicBaeqqer.Tagging.Tests.Library;

namespace ComicBaeqqer.Tagging.Tests.Sorting;

/// <summary>The filing rig (shares Down and Lib, real ZIP stack, SQLite change log) plus the folder sort service.</summary>
internal sealed class SortRig : IDisposable
{
    public SortRig(bool readOnlyLibrary = false, IFilingIo? io = null)
    {
        Filing = new FilingRig(io, readOnlyLibrary);
        Service = new FolderSortService(
            Filing.Tagging,
            new FileRenamer(new MetadataTemplateFormatter(), Filing.Policy),
            Filing.Policy,
            Filing.Ops,
            Filing.Locks,
            Filing.Events,
            io,
            Filing.Log);
    }

    public FilingRig Filing { get; }

    public FolderSortService Service { get; }

    public AppSettings Settings => Filing.Settings;

    public string Down => Filing.Down;

    public string Lib => Filing.Lib;

    public string InDown(string relative) => Path.Combine(Down, relative.Replace('/', Path.DirectorySeparatorChar));

    public string InLib(string relative) => Filing.InLib(relative);

    public string Tagged(string relative, string series = "Saga", string? number = "1", string? moreTags = null) => Filing.Tagged(relative, series, number, moreTags: moreTags);

    public string TaggedInLib(string relative, string series = "Saga", string? number = "1") => Filing.TaggedAt(InLib(relative), series, number);

    public FolderSortRequest Request(params string[] paths) => new() { Paths = paths, Context = Filing.Context() };

    public Task<FolderSortPlan> PreviewAsync(FolderSortRequest request) => Service.PreviewAsync(request, CancellationToken.None);

    public async Task<FolderSortRunResult> SortAsync(FolderSortRequest request, Guid? job = null)
    {
        var plan = await PreviewAsync(request);
        return await Service.ExecuteAsync(plan, job ?? Guid.NewGuid(), null, CancellationToken.None);
    }

    public Task<IReadOnlyList<ChangeLogEntry>> EntriesAsync(Guid job) => Filing.EntriesAsync(job);

    public void Dispose() => Filing.Dispose();
}
