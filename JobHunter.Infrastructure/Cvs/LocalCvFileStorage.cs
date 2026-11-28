using JobHunter.Application.Cvs;
using Microsoft.Extensions.Options;

namespace JobHunter.Infrastructure.Cvs;

public class StorageOptions
{
    /// <summary>Directory for CV files. Must be outside wwwroot. Relative paths resolve against the app content root.</summary>
    public string CvRoot { get; set; } = "App_Data/cvs";
}

public class LocalCvFileStorage : ICvFileStorage
{
    private readonly string _root;

    public LocalCvFileStorage(IOptions<StorageOptions> options, ContentRootProvider contentRoot)
    {
        var configured = options.Value.CvRoot;
        _root = Path.GetFullPath(Path.IsPathRooted(configured) ? configured : Path.Combine(contentRoot.Path, configured));
        Directory.CreateDirectory(_root);
    }

    public async Task<string> SaveAsync(string userId, Stream content, string extension, CancellationToken ct = default)
    {
        // Random file name; the user id is only a folder, the original name is never used on disk.
        var name = Guid.NewGuid().ToString("N");
        var relative = Path.Combine(name[..2], name + extension);
        var full = Resolve(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await using var fs = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await content.CopyToAsync(fs, ct);
        return relative;
    }

    public Stream Open(string storedPath) =>
        new FileStream(Resolve(storedPath), FileMode.Open, FileAccess.Read, FileShare.Read);

    public void Delete(string storedPath)
    {
        var full = Resolve(storedPath);
        if (File.Exists(full)) File.Delete(full);
    }

    private string Resolve(string relative)
    {
        var full = Path.GetFullPath(Path.Combine(_root, relative));
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Invalid file path.");
        return full;
    }
}

public record ContentRootProvider(string Path);
