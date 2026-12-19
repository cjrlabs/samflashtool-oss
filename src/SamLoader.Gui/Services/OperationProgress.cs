using SamLoader.Gui.Resources;
using SamLoader.Core.Fus;
using SamLoader.Core.Odin;

namespace SamLoader.Gui.Services;

/// <summary>
/// Thread-safe progress state written by background operations and polled by the UI.
/// </summary>
public sealed class OperationProgress(Action<string> log, Func<bool> verbose) : IDownloadProgress, IFlashProgress
{
    private long _length;
    private long _position;
    private long _generation;
    private volatile string _label = "";

    /// <summary>Raised (on a background thread) for flash lifecycle events.</summary>
    public event Action<FlashEvent>? FlashEvent;

    public long Length => Interlocked.Read(ref _length);
    public long Position => Interlocked.Read(ref _position);
    public string Label => _label;

    /// <summary>Incremented whenever the position is reset, so speed calculations can restart.</summary>
    public long Generation => Interlocked.Read(ref _generation);

    public void SetLength(long length) => Interlocked.Exchange(ref _length, length);

    public void SetPosition(long position)
    {
        Interlocked.Exchange(ref _position, position);
        Interlocked.Increment(ref _generation);
    }

    public void Increment(long bytes) => Interlocked.Add(ref _position, bytes);

    public void Log(string message) => log(message);

    public void LogVerbose(string message)
    {
        if (verbose())
            log(message);
    }

    public void OnEvent(FlashEvent e)
    {
        switch (e.Kind)
        {
            case FlashEventKind.PartitionStart:
                Start(Loc.F(Strings.FlashingFormat, e.Name), e.Size);
                log(Loc.F(Strings.FlashingLogFormat, e.Name, Format.Bytes(e.Size)));
                break;
            case FlashEventKind.Md5Start:
                Start(Loc.F(Strings.Md5CheckingFormat, e.Name), e.Size);
                log(Loc.F(Strings.Md5CheckingLogFormat, e.Name));
                break;
            case FlashEventKind.PartitionEnd:
                log("✔ " + Loc.F(Strings.FlashedFormat, e.Name));
                break;
            case FlashEventKind.PartitionFail:
                log("✘ " + Loc.F(Strings.FlashFailedFormat, e.Name));
                break;
            case FlashEventKind.Md5End:
                log("✔ " + Loc.F(Strings.Md5OkFormat, e.Name));
                break;
            case FlashEventKind.Md5Fail:
                log("✘ " + Loc.F(Strings.Md5FailedFormat, e.Name));
                break;
        }
        FlashEvent?.Invoke(e);
    }

    public void Start(string label, long length)
    {
        _label = label;
        Interlocked.Exchange(ref _length, length);
        SetPosition(0);
    }

    public void Reset() => Start("", 0);
}

public static class Format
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

    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:D2}:{t.Seconds:D2}" : $"{t.Minutes:D2}:{t.Seconds:D2}";
}

/// <summary>Computes a smoothed transfer rate from periodic position samples.</summary>
public sealed class RateMeter
{
    private readonly Queue<(DateTime Time, long Position)> _samples = new();
    private long _generation = -1;

    public double Sample(long position, long generation)
    {
        var now = DateTime.UtcNow;
        if (generation != _generation)
        {
            _samples.Clear();
            _generation = generation;
        }
        _samples.Enqueue((now, position));
        while (_samples.Count > 2 && now - _samples.Peek().Time > TimeSpan.FromSeconds(5))
            _samples.Dequeue();

        var first = _samples.Peek();
        var seconds = (now - first.Time).TotalSeconds;
        return seconds > 0.5 ? Math.Max(position - first.Position, 0) / seconds : 0;
    }
}
