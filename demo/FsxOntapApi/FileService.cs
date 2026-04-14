namespace FsxOntapApi;

public interface IFileService
{
    IEnumerable<string> List();
    Task<string?> ReadAsync(string name);
    Task WriteAsync(string name, string content);
    bool Delete(string name);
}

public class FileService(string mountPath) : IFileService
{
    public IEnumerable<string> List() =>
        Directory.Exists(mountPath)
            ? Directory.GetFiles(mountPath).Select(Path.GetFileName!)
            : [];

    public async Task<string?> ReadAsync(string name)
    {
        var path = Path.Combine(mountPath, name);
        return File.Exists(path) ? await File.ReadAllTextAsync(path) : null;
    }

    public async Task WriteAsync(string name, string content) =>
        await File.WriteAllTextAsync(Path.Combine(mountPath, name), content);

    public bool Delete(string name)
    {
        var path = Path.Combine(mountPath, name);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }
}
