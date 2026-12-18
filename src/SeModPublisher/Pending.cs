namespace SeModPublisher;

/// <summary>What a target would publish: commits per branch it can publish from, read without switching branch.</summary>
internal static class Pending
{
    public sealed record BranchCommits(string Branch, IReadOnlyList<string> Subjects, bool Current);

    /// <summary>
    /// For each local branch the target may publish from: its commits after the target's last publish tag and after
    /// <paramref name="since"/> (the item's last update). A target without "branch" may publish from any branch:
    /// then only the current branch is looked at.
    /// </summary>
    public static IReadOnlyList<BranchCommits> For(Git git, TargetConfig target, DateTimeOffset? since, int max = 100)
    {
        var current = git.Branch();
        var branches = target.Branches.Count == 0
            ? [current]
            : git.LocalBranches().Where(b => BranchPatterns.Matches(target.Branches, b)).ToList();
        var lastTag = git.LatestTag(target.Name + "/");
        return branches
            .Select(b => new BranchCommits(b, git.Subjects(lastTag, since, max, rev: b == current ? "HEAD" : "refs/heads/" + b), b == current))
            .OrderByDescending(b => b.Current).ThenBy(b => b.Branch, StringComparer.Ordinal)
            .ToList();
    }
}
