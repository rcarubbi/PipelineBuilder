using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Infrastructure.Files;

public sealed class ServerPaths(IOptions<PipelineFileOptions> options, IHostEnvironment environment)
{
    public string Input(string path)
    {
        if (path.StartsWith("managed:", StringComparison.Ordinal))
        {
            var parts = path["managed:".Length..].Split(':', 2);
            if (parts.Length == 2 && Guid.TryParse(Path.GetFileNameWithoutExtension(parts[1]), out var id))
            {
                var pipelineId = Guid.TryParse(parts[0], out var parsed) ? parsed : (Guid?)null;
                var extension = Path.GetExtension(parts[1]);
                if (extension.Length <= 128) return ManagedInput(id, extension, pipelineId);
            }
        }
        return Resolve(options.Value.InputRoot, path, true);
    }
    public string Database(string path)
    {
        if (string.IsNullOrWhiteSpace(options.Value.DatabaseRoot))
            throw new PipelineDataException("Configure Files:DatabaseRoot before using SQLite.");
        if (Path.IsPathRooted(path) || path.Contains(':') || path.Replace('\\', '/').Split('/').Any(part => part is "" or "." or ".."))
            throw new PipelineDataException("Database path must be relative to the configured database directory.");
        return Resolve(options.Value.DatabaseRoot, path, true);
    }
    internal string InputRoot => Root(options.Value.InputRoot);
    public string WatchInput(string path) => Resolve(options.Value.InputRoot, path, true, requireExists: false);

    public string Output(string path) => Resolve(options.Value.OutputRoot, path, false);
    public string ManagedInput(Guid id, string extension, Guid? pipelineId = null) =>
        Path.Combine(Root(options.Value.InputRoot), "managed", pipelineId?.ToString("N") ?? "shared", id.ToString("N") + extension);
    public string ManagedOutput(Guid runId, string path)
    {
        var name = Path.GetFileName(path);
        if (string.IsNullOrWhiteSpace(name)) throw new PipelineDataException("Output filename is required.");
        var directory = Path.Combine(Root(options.Value.OutputRoot), "runs", runId.ToString("N"));
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, name);
    }

    private string Root(string configuredRoot) => Path.GetFullPath(configuredRoot, environment.ContentRootPath);

    private string Resolve(string configuredRoot, string path, bool input, bool requireExists = true)
    {
        try
        {
            var root = Path.GetFullPath(configuredRoot, environment.ContentRootPath);
            var full = Path.GetFullPath(path, root);
            var relative = Path.GetRelativePath(root, full);
            if (relative == "." || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                Path.IsPathRooted(relative) || relative.Contains(':')) throw new PipelineDataException("File path must stay inside the configured data directory.");
            for (var entry = full; !string.IsNullOrEmpty(entry); entry = Path.GetDirectoryName(entry))
            {
                if ((File.Exists(entry) || Directory.Exists(entry)) && File.GetAttributes(entry).HasFlag(FileAttributes.ReparsePoint))
                    throw new PipelineDataException("Symbolic links and reparse points are not allowed in data paths.");
            }
            if (input && requireExists && !File.Exists(full)) throw new PipelineDataException("Input file does not exist in the input directory.");
            if (!input && !Directory.Exists(Path.GetDirectoryName(full))) throw new PipelineDataException("Output directory does not exist.");
            if (!input && (File.Exists(full) || Directory.Exists(full))) throw new PipelineDataException("Output already exists; choose a different filename.");
            return full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or UnauthorizedAccessException)
        {
            throw new PipelineDataException("File path is invalid or inaccessible.", inner: ex);
        }
    }
}
