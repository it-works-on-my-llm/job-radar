namespace JobRadar.Data;

/// <summary>
/// Proof that this is the only running copy of the app: instance.lock in the runtime folder, held open with no sharing
/// until disposed. The operating system enforces it across processes (a share-none open on Windows, an exclusive flock
/// on Linux and macOS), so it's released even if the app crashes. The file itself is never deleted.
/// </summary>
public sealed class InstanceLock : IDisposable
{
    public const string FileName = "instance.lock";

    // Windows ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION as HRESULTs; on Unix the HResult is the raw errno,
    // EWOULDBLOCK, which is 11 on Linux and 35 on macOS.
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);
    private const int LinuxWouldBlock = 11;
    private const int MacWouldBlock = 35;

    private readonly FileStream _file;

    private InstanceLock(FileStream file) => _file = file;

    /// <summary>
    /// Takes the lock in <paramref name="runtimeDirectory"/>, or returns null when another holder has it. Any other
    /// failure, such as a missing folder or no permission, throws.
    /// </summary>
    public static InstanceLock? TryAcquire(string runtimeDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(runtimeDirectory);
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            return new InstanceLock(new FileStream(Path.Join(runtimeDirectory, FileName), options));
        }
        catch (IOException exception) when (IsHeldElsewhere(exception))
        {
            return null;
        }
    }

    public void Dispose() => _file.Dispose();

    // Only the plain IOException a sharing conflict raises; subclasses (missing folder, path too long) never match.
    private static bool IsHeldElsewhere(IOException exception) =>
        exception.GetType() == typeof(IOException) && exception.HResult switch
        {
            SharingViolation or LockViolation => OperatingSystem.IsWindows(),
            LinuxWouldBlock => OperatingSystem.IsLinux(),
            MacWouldBlock => OperatingSystem.IsMacOS(),
            _ => false,
        };
}
