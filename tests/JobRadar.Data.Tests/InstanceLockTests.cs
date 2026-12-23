using System.Diagnostics;

namespace JobRadar.Data.Tests;

public sealed class InstanceLockTests : IDisposable
{
    // Long, because a busy Windows runner can take over 30 seconds to start PowerShell.
    private static readonly TimeSpan _timeout = TimeSpan.FromMinutes(2);

    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-lock-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void ASecondLockFailsWhileTheFirstIsHeldAndSucceedsAfterRelease()
    {
        var first = InstanceLock.TryAcquire(_folder);
        Assert.NotNull(first);

        Assert.Null(InstanceLock.TryAcquire(_folder));

        first.Dispose();
        using var second = InstanceLock.TryAcquire(_folder);
        Assert.NotNull(second);
    }

    [Fact]
    public async Task ALockHeldByAnotherProcessBlocksItUntilThatProcessExits()
    {
        var path = Path.Join(_folder, InstanceLock.FileName);
        using var holder = Process.Start(HolderStartInfo(path));
        Assert.NotNull(holder);
        var cancellation = TestContext.Current.CancellationToken;
        Assert.Equal("held", await holder.StandardOutput.ReadLineAsync(cancellation).AsTask().WaitAsync(_timeout, cancellation));

        Assert.Null(InstanceLock.TryAcquire(_folder));

        holder.StandardInput.Close();
        await holder.WaitForExitAsync(cancellation).WaitAsync(_timeout, cancellation);
        using var after = InstanceLock.TryAcquire(_folder);
        Assert.NotNull(after);
    }

    [Fact]
    public void ReleasingKeepsTheFile()
    {
        InstanceLock.TryAcquire(_folder)?.Dispose();

        Assert.True(File.Exists(Path.Join(_folder, InstanceLock.FileName)));
    }

    [Fact]
    public void AMissingFolderThrows() =>
        Assert.Throws<DirectoryNotFoundException>(() => InstanceLock.TryAcquire(Path.Join(_folder, "missing")));

    // A separate process takes the same OS lock .NET takes for FileShare.None (a share-none open on Windows, an
    // exclusive flock on Unix), prints "held", and keeps it until its standard input closes.
    private static ProcessStartInfo HolderStartInfo(string path)
    {
        var info = new ProcessStartInfo { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        if (OperatingSystem.IsWindows())
        {
            info.FileName = "powershell";
            info.ArgumentList.Add("-NoProfile");
            info.ArgumentList.Add("-NonInteractive");
            info.ArgumentList.Add("-Command");
            info.ArgumentList.Add(
                $"$f = [IO.File]::Open('{path.Replace("'", "''", StringComparison.Ordinal)}', 'OpenOrCreate', 'ReadWrite', 'None'); " +
                "[Console]::Out.WriteLine('held'); [Console]::Out.Flush(); [void][Console]::In.ReadToEnd(); $f.Close()");
        }
        else
        {
            info.FileName = "python3";
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add(
                "import fcntl, sys\n" +
                "f = open(sys.argv[1], 'a+')\n" +
                "fcntl.flock(f, fcntl.LOCK_EX | fcntl.LOCK_NB)\n" +
                "print('held', flush=True)\n" +
                "sys.stdin.read()\n");
            info.ArgumentList.Add(path);
        }

        return info;
    }
}
