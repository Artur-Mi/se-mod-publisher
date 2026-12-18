using System.Runtime.InteropServices;

namespace SeModPublisher;

/// <summary>
/// libsteam_api writes chatter ("[S_API] SteamAPI_Init(): Loaded …", breakpad lines) straight to the process's
/// stdout/stderr. On Unix, point those descriptors at /dev/null while it runs.
/// </summary>
internal static partial class NativeOutput
{
    public static IDisposable Silence()
    {
        if (OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("SEMOD_STEAM_VERBOSE") == "1") return new Restore([]);
        Console.Out.Flush();
        Console.Error.Flush();
        var devNull = open("/dev/null", 1 /* O_WRONLY */);
        if (devNull < 0) return new Restore([]);
        var saved = new List<(int fd, int copy)>();
        foreach (var fd in new[] { 1, 2 })
        {
            var copy = dup(fd);
            if (copy >= 0 && dup2(devNull, fd) >= 0) saved.Add((fd, copy));
        }
        close(devNull);
        return new Restore(saved);
    }

    sealed class Restore(List<(int fd, int copy)> saved) : IDisposable
    {
        public void Dispose()
        {
            foreach (var (fd, copy) in saved) { dup2(copy, fd); close(copy); }
            saved.Clear();
        }
    }

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)] private static partial int open(string path, int flags);
    [LibraryImport("libc")] private static partial int dup(int fd);
    [LibraryImport("libc")] private static partial int dup2(int fd, int fd2);
    [LibraryImport("libc")] private static partial int close(int fd);
}
