namespace SamLoader.Gui.Services;

/// <summary>
/// Writes the log of each session to <c>%LocalAppData%\SamFlashTool\logs\SamFlashTool-yyyyMMdd-HHmmss.log</c>
/// (for support), keeping the newest <see cref="KeepFiles"/> files. Logging must never break the app: any file
/// error turns the file log off for the session.
/// </summary>
public sealed class LogFile : IDisposable
{
    public const int KeepFiles = 20;

    public static string Directory { get; } = System.IO.Path.Combine(AppPaths.DataDirectory, "logs");

    private StreamWriter? _writer;

    public string? FilePath { get; }

    public LogFile()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            DeleteOld();
            FilePath = System.IO.Path.Combine(Directory, $"SamFlashTool-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            _writer = new StreamWriter(new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.Read)) { AutoFlush = false };
            _writer.WriteLine($"# {DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _writer = null;
        }
    }

    private static void DeleteOld()
    {
        // Leave room for the file of this session.
        var old = new DirectoryInfo(Directory).GetFiles("SamFlashTool-*.log")
            .OrderByDescending(f => f.Name, StringComparer.Ordinal)
            .Skip(KeepFiles - 1);
        foreach (var f in old)
        {
            try { f.Delete(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Writes a batch of lines (called on the UI thread) and flushes, so a crash loses nothing.</summary>
    public void Write(IReadOnlyList<string> lines)
    {
        if (_writer == null || lines.Count == 0)
            return;
        try
        {
            foreach (var line in lines)
                _writer.WriteLine(line);
            _writer.Flush();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            _writer = null;
        }
    }

    public void Dispose()
    {
        try { _writer?.Dispose(); }
        catch (IOException) { }
        _writer = null;
    }
}
