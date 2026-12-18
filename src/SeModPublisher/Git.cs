using System.Diagnostics;

namespace SeModPublisher;

internal sealed class Git(string repoDir)
{
    public string Run(params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = repoDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process p;
        try { p = Process.Start(psi)!; }
        catch (System.ComponentModel.Win32Exception) { throw new UserException("git not found on PATH"); }
        using (p)
        {
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0) throw new UserException($"git {string.Join(' ', args)}: {stderr.Trim()}");
            return stdout.Result;
        }
    }

    public bool IsRepo()
    {
        try { return Run("rev-parse", "--is-inside-work-tree").Trim() == "true"; }
        catch (UserException) { return false; }
    }

    public string Branch() => Run("rev-parse", "--abbrev-ref", "HEAD").Trim();
    public string ShortHead() => Run("rev-parse", "--short", "HEAD").Trim();

    /// <summary>Uncommitted changes (including untracked files) under a path, as porcelain lines.</summary>
    public IReadOnlyList<string> Changes(string path) =>
        Lines(Run("status", "--porcelain", "--untracked-files=all", "--", path));

    /// <summary>Files under a path that .gitignore hides: they are on disk, so they get uploaded, but are not in any commit.</summary>
    public IReadOnlyList<string> IgnoredFiles(string path) =>
        Lines(Run("ls-files", "--others", "--ignored", "--exclude-standard", "--", path));

    public string? LatestTag(string prefix) =>
        Lines(Run("tag", "--list", $"{prefix}*", "--sort=-creatordate")).FirstOrDefault();

    /// <summary>Local branch names.</summary>
    public IReadOnlyList<string> LocalBranches() =>
        Lines(Run("for-each-ref", "--format=%(refname:short)", "refs/heads"));

    /// <summary>
    /// Subjects of commits on <paramref name="rev"/> after <paramref name="sinceTag"/> (if any) and newer than
    /// <paramref name="since"/> (if any).
    /// </summary>
    public IReadOnlyList<string> Subjects(string? sinceTag, DateTimeOffset? since, int max, string rev = "HEAD")
    {
        var args = new List<string> { "log", "--no-merges", "--format=%s", $"-n{max}" };
        if (since is { } s) args.Add($"--since={s.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}");
        args.Add(sinceTag != null ? $"{sinceTag}..{rev}" : rev);
        args.Add("--");
        return Lines(Run([.. args]));
    }

    public void Tag(string name) => Run("tag", name);

    static IReadOnlyList<string> Lines(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
