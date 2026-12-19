namespace SamLoader.Core.Odin;

/// <summary>Lifecycle events emitted during flashing and MD5 verification.</summary>
public enum FlashEventKind
{
    PartitionStart,
    PartitionEnd,
    PartitionFail,
    Md5Start,
    Md5End,
    Md5Fail,
}

/// <summary>A flashing / verification lifecycle event.</summary>
/// <param name="Kind">The event type.</param>
/// <param name="Name">Partition or package file name.</param>
/// <param name="Size">Total size in bytes (for *Start events).</param>
/// <param name="Package">Path of the package (or image file) the event belongs to.</param>
public readonly record struct FlashEvent(FlashEventKind Kind, string Name, long Size = 0, string? Package = null);

/// <summary>Receives flash/upload progress and status messages. Implementations must be thread-safe.</summary>
public interface IFlashProgress
{
    /// <summary>Sets the total length of the current operation in bytes.</summary>
    void SetLength(long length) { }

    /// <summary>Increments the current operation's progress.</summary>
    void Increment(long bytes) { }

    /// <summary>Logs a standard message.</summary>
    void Log(string message) { }

    /// <summary>Logs a verbose message.</summary>
    void LogVerbose(string message) { }

    /// <summary>Handles a lifecycle event.</summary>
    void OnEvent(FlashEvent e) { }
}

/// <summary>A progress sink that discards everything.</summary>
public sealed class NullFlashProgress : IFlashProgress
{
    public static readonly NullFlashProgress Instance = new();
}
