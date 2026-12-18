namespace SeModPublisher;

internal static class Status
{
    public static async Task<int> Show(RepoConfig config, SteamSession steam, TextWriter output)
    {
        var git = new Git(config.RepoDir);
        var isRepo = git.IsRepo();
        output.WriteLine($"Steam  {steam.PersonaName} ({steam.User})");
        output.WriteLine($"Repo   {config.RepoDir}{(isRepo ? $" on {git.Branch()} @ {git.ShortHead()}" : " (not a git repository)")}");

        var items = await steam.GetItems(config.Targets.Values.Where(t => !t.IsNew).Select(t => t.WorkshopId).ToList());
        foreach (var t in config.Targets.Values)
        {
            output.WriteLine();
            if (t.IsNew)
            {
                output.WriteLine($"{t.Name}: no Workshop item yet (publish creates one{(t.Title == null ? "; needs a \"title\"" : "")})");
                if (isRepo) PrintPending(output, git, t, since: null);
                continue;
            }
            if (!items.TryGetValue(t.WorkshopId, out var item))
            {
                output.WriteLine($"{t.Name}: item {t.WorkshopId} NOT FOUND");
                continue;
            }
            var canPublish = item.Owner == steam.User;
            output.WriteLine($"{t.Name}: \"{item.Title}\" {SteamSession.ItemUrl(item.Id)}");
            output.WriteLine($"  branch   {(t.Branches.Count == 0 ? "any" : string.Join(", ", t.Branches))}");
            output.WriteLine($"  owner    {item.Owner} {(canPublish ? "(you: can publish)" : "(other account: switch Steam to publish)")}");
            output.WriteLine($"  item     {item.Visibility}, tags {string.Join(", ", item.Tags)}, {item.Size / 1048576.0:F1} MiB, updated {item.Updated.ToLocalTime():yyyy-MM-dd HH:mm}");
            if (isRepo) PrintPending(output, git, t, item.Updated);
        }
        return ExitCodes.Ok;
    }

    static void PrintPending(TextWriter output, Git git, TargetConfig t, DateTimeOffset? since)
    {
        var pending = Pending.For(git, t, since);
        if (pending.Count == 0)
        {
            output.WriteLine($"  pending  no local branch matches {BranchPatterns.Describe(t.Branches)}");
            return;
        }
        var label = since == null ? "unpublished" : "since the last update";
        foreach (var b in pending)
        {
            var count = b.Subjects.Count == 0 ? "nothing new" : $"{b.Subjects.Count}{(b.Subjects.Count >= 100 ? "+" : "")} commit(s) {label}";
            output.WriteLine($"  pending  {b.Branch}{(b.Current ? " (checked out)" : "")}: {count}");
        }
    }
}
