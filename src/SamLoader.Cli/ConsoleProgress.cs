using System.Diagnostics;
using SamLoader.Core.Fus;
using SamLoader.Core.Odin;

namespace SamLoader.Cli;

/// <summary>Single-line console progress bar shared by download and flash output.</summary>
internal sealed class ConsoleProgress(bool verbose) : IDownloadProgress, IFlashProgress
{
    private readonly object _lock = new();
    private readonly Stopwatch _watch = new();
    private long _length;
    private long _position;
    private long _startPosition;
    private string _label = "";
    private bool _barVisible;
    private long _lastDraw;

    public long Position => Interlocked.Read(ref _position);

    public void SetLength(long length)
    {
        lock (_lock)
        {
            _length = length;
            Draw(force: true);
        }
    }

    public void SetPosition(long position)
    {
        lock (_lock)
        {
            Interlocked.Exchange(ref _position, position);
            _startPosition = position;
            _watch.Restart();
            Draw(force: true);
        }
    }

    public void Increment(long bytes)
    {
        Interlocked.Add(ref _position, bytes);
        lock (_lock)
            Draw(force: false);
    }

    public void Log(string message)
    {
        lock (_lock)
        {
            ClearBar();
            Console.WriteLine(message);
            Draw(force: true);
        }
    }

    public void LogVerbose(string message)
    {
        if (verbose)
            Log(message);
    }

    public void OnEvent(FlashEvent e)
    {
        lock (_lock)
        {
            switch (e.Kind)
            {
                case FlashEventKind.PartitionStart:
                case FlashEventKind.Md5Start:
                    _label = e.Kind == FlashEventKind.PartitionStart
                        ? $"Flashing {e.Name}"
                        : $"Verifying MD5 checksum for {e.Name}";
                    _length = e.Size;
                    Interlocked.Exchange(ref _position, 0);
                    _startPosition = 0;
                    _watch.Restart();
                    Draw(force: true);
                    break;
                case FlashEventKind.PartitionEnd:
                    Finish($"{e.Name} flash successful");
                    break;
                case FlashEventKind.PartitionFail:
                    Finish($"{e.Name} flash failed");
                    break;
                case FlashEventKind.Md5End:
                    Finish($"{e.Name} MD5 verification successful");
                    break;
                case FlashEventKind.Md5Fail:
                    Finish($"{e.Name} MD5 verification failed");
                    break;
            }
        }
    }

    /// <summary>Starts a labelled progress bar (used for downloads).</summary>
    public void Begin(string label)
    {
        lock (_lock)
        {
            _label = label;
            _watch.Restart();
        }
    }

    public void Finish(string? message = null)
    {
        lock (_lock)
        {
            Draw(force: true);
            if (_barVisible)
                Console.WriteLine();
            _barVisible = false;
            if (message != null)
                Console.WriteLine(message);
            _label = "";
            _length = 0;
        }
    }

    private static int WindowWidth
    {
        get
        {
            try { return Console.WindowWidth; }
            catch (IOException) { return 120; }
        }
    }

    private void ClearBar()
    {
        if (!_barVisible)
            return;
        if (Console.IsOutputRedirected)
            Console.WriteLine();
        else
            Console.Write("\r" + new string(' ', Math.Max(WindowWidth - 1, 40)) + "\r");
        _barVisible = false;
    }

    private void Draw(bool force)
    {
        if (_length <= 0)
            return;
        var now = _watch.ElapsedMilliseconds;
        if (!force && now - _lastDraw < 250)
            return;
        if (Console.IsOutputRedirected && !force)
            return;
        _lastDraw = now;

        var pos = Math.Min(Position, _length);
        var fraction = (double)pos / _length;
        const int width = 30;
        var filled = (int)(fraction * width);
        var elapsed = _watch.Elapsed.TotalSeconds;
        var speed = elapsed > 0.5 ? (pos - _startPosition) / elapsed : 0;
        var eta = speed > 0 ? TimeSpan.FromSeconds((_length - pos) / speed) : TimeSpan.Zero;

        var line = $"[{new string('#', filled)}{new string('-', width - filled)}] {Format.Bytes(pos)}/{Format.Bytes(_length)} " +
                   $"({Format.Bytes((long)speed)}/s) ETA {eta:hh\\:mm\\:ss}";
        if (_label.Length > 0)
            line = _label + " " + line;

        if (Console.IsOutputRedirected)
        {
            Console.WriteLine(line);
            return;
        }
        var maxWidth = Math.Max(WindowWidth - 1, 40);
        if (line.Length > maxWidth)
            line = line[..maxWidth];
        Console.Write("\r" + line.PadRight(maxWidth));
        _barVisible = true;
    }
}

internal static class Format
{
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double v = bytes;
        var u = 0;
        while (v >= 1024 && u < units.Length - 1)
        {
            v /= 1024;
            u++;
        }
        return u == 0 ? $"{bytes} B" : $"{v:F2} {units[u]}";
    }
}
