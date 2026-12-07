using PipelineBuilder.Application.Contracts;

namespace PipelineBuilder.Infrastructure.Files;

internal sealed class RunOutputFile(string path) : IDisposable
{
    private string? _temporary;
    private readonly List<FinalizedRunOutput> _parts = [];

    public IReadOnlyList<FinalizedRunOutput> Parts => _parts;
    public string BasePath => path;

    public FileStream OpenWrite()
    {
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        _temporary = temporary;
        return stream;
    }

    public FinalizedRunOutput? Finish(Guid runId, bool overwrite = false)
    {
        var temporary = _temporary ?? throw new InvalidOperationException("The run output has not been staged.");
        var output = runId == Guid.Empty ? null : new FinalizedRunOutput(Path.GetFileName(path), new FileInfo(temporary).Length);
        File.Move(temporary, path, overwrite);
        _temporary = null;
        return output;
    }

    public static string PartPath(string originalPath, long part)
    {
        var extension = Path.GetExtension(originalPath);
        return Path.Combine(Path.GetDirectoryName(originalPath)!, $"{Path.GetFileNameWithoutExtension(originalPath)}_{part}{extension}");
    }

    public void RecordPart(string name, long size)
    {
        var existing = _parts.FindIndex(part => part.Name == name);
        if (existing >= 0) _parts[existing] = new(name, size);
        else _parts.Add(new(name, size));
    }

    public void Dispose()
    {
        if (_temporary is not null && File.Exists(_temporary)) File.Delete(_temporary);
    }
}
