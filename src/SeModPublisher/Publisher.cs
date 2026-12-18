using System.Text;

namespace SeModPublisher;

internal sealed record PublishOptions(bool DryRun, bool Yes, string? Message, bool AllowDirty, bool AnyBranch, bool NoTag, bool SkipScriptCheck = false);

/// <summary>Everything a publish would send, worked out before anything is uploaded.</summary>
internal sealed class PublishPlan
{
    public required TargetConfig Target { get; init; }
    public required string SourceDir { get; init; }
    public required string Branch { get; init; }
    public required string Head { get; init; }
    public required WorkshopItem? Live { get; init; }
    public required ModContent.StageResult Stage { get; init; }
    public required string ModVersion { get; init; }
    public required string Metadata { get; init; }
    public required IReadOnlyList<string> Tags { get; init; }
    public required string? Preview { get; init; }
    public required string? Title { get; init; }
    public required string? Description { get; init; }
    public required Visibility? Visibility { get; init; }
    public required string ChangeNote { get; init; }
    public required string? LastTag { get; init; }
    public List<string> Problems { get; } = [];
    public List<string> Warnings { get; } = [];
}

internal sealed class Publisher(RepoConfig config, SteamSession steam, TextWriter output)
{
    readonly Git git = new(config.RepoDir);

    /// <param name="targetName">Null: the target that publishes from the current branch.</param>
    public async Task<int> Publish(string? targetName, PublishOptions options)
    {
        TargetConfig target;
        if (targetName != null) target = config.Get(targetName);
        else
        {
            if (!git.IsRepo()) throw new UserException($"{config.RepoDir} is not a git repository");
            var branch = git.Branch();
            target = config.ForBranch(branch);
            output.WriteLine($"(target {target.Name}, from branch {branch})");
        }
        var plan = await BuildPlan(target, options);
        Print(plan);
        CheckScripts(plan, options);

        if (plan.Problems.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("Cannot publish:");
            foreach (var p in plan.Problems) output.WriteLine($"  ✗ {p}");
            return ExitCodes.Blocked;
        }
        if (options.DryRun)
        {
            output.WriteLine();
            output.WriteLine("Dry run: nothing uploaded.");
            return ExitCodes.Ok;
        }
        if (!options.Yes && !Confirm(plan)) { output.WriteLine("Cancelled."); return ExitCodes.Cancelled; }

        return await Execute(plan, options);
    }

    internal async Task<PublishPlan> BuildPlan(TargetConfig target, PublishOptions options)
    {
        if (!git.IsRepo()) throw new UserException($"{config.RepoDir} is not a git repository");
        var source = Path.GetFullPath(Path.Combine(config.RepoDir, target.Source));
        var problems = new List<string>();
        var warnings = new List<string>();

        // Git state
        var branch = git.Branch();
        var head = git.ShortHead();
        if (!BranchPatterns.Matches(target.Branches, branch))
            (options.AnyBranch ? warnings : problems).Add($"on branch \"{branch}\"; target {target.Name} publishes from {BranchPatterns.Describe(target.Branches)} (--any-branch to override)");
        var changes = git.Changes(target.Source);
        if (changes.Count > 0)
            (options.AllowDirty ? warnings : problems).Add($"uncommitted changes in {target.Source}/ (--allow-dirty to override):\n      " + string.Join("\n      ", changes.Take(10)) + (changes.Count > 10 ? $"\n      … {changes.Count - 10} more" : ""));
        var prefix = target.Source.TrimEnd('/', '\\') + "/";
        var ignored = git.IgnoredFiles(target.Source)
            .Where(f => ModContent.DropReason(f.StartsWith(prefix, StringComparison.Ordinal) ? f[prefix.Length..] : f) == null).ToList();
        if (ignored.Count > 0)
            warnings.Add($"{ignored.Count} git-ignored file(s) in {target.Source}/ will be uploaded although no commit has them: " + string.Join(", ", ignored.Take(5)) + (ignored.Count > 5 ? ", …" : ""));

        // Steam side
        WorkshopItem? live = null;
        if (target.IsNew)
        {
            if (target.Title == null) problems.Add($"target {target.Name} has no workshopId, so a new item would be created: give it a \"title\" in {RepoConfig.FileName}");
            if (target.SteamIdOwner != 0 && target.SteamIdOwner != steam.User)
                problems.Add($"Steam is logged in as {steam.User}, but {target.Name} belongs to {target.SteamIdOwner}: switch Steam account");
        }
        else
        {
            var items = await steam.GetItems([target.WorkshopId]);
            if (!items.TryGetValue(target.WorkshopId, out live))
                problems.Add($"Workshop item {target.WorkshopId} not found (deleted, or hidden from this account)");
            else
            {
                if (live.AppId != SteamSession.SpaceEngineersAppId) problems.Add($"item {live.Id} belongs to app {live.AppId}, not Space Engineers");
                if (live.Owner != steam.User) problems.Add($"Steam is logged in as {steam.User}, but item {live.Id} is owned by {live.Owner}: switch Steam account");
                if (target.SteamIdOwner != 0 && target.SteamIdOwner != live.Owner) warnings.Add($"{RepoConfig.FileName} says owner {target.SteamIdOwner}, Workshop says {live.Owner}");
                if (live.Banned) warnings.Add("Steam marks this item as banned");
            }
        }

        // Content
        var version = ModContent.ReadModVersion(source);
        var stage = ModContent.Stage(source, StageDir(target), version);
        var description = target.DescriptionFile is { } df ? ReadDescription(df) : null;

        var lastTag = git.LatestTag(target.Name + "/");
        var subjects = git.Subjects(lastTag, live?.Updated, max: 40);
        var plan = new PublishPlan
        {
            Target = target,
            SourceDir = source,
            Branch = branch,
            Head = head,
            Live = live,
            Stage = stage,
            ModVersion = version,
            Metadata = ModContent.SerializeMetadata(version),
            // No tags configured: keep the item's categories (mod / NoScripts are worked out again).
            Tags = ModContent.BuildTags(target.Tags.Count > 0 ? target.Tags : live?.Tags ?? [], stage.HasScripts),
            Preview = ModContent.FindPreview(source),
            // As the game: keep the live title unless one is configured.
            Title = target.Title,
            Description = description,
            Visibility = target.Visibility ?? (target.IsNew ? Visibility.Private : null),
            ChangeNote = BuildChangeNote(options.Message, head, branch, subjects),
            LastTag = lastTag,
        };
        plan.Problems.AddRange(problems);
        plan.Warnings.AddRange(warnings);
        if (live != null && subjects.Count == 0) plan.Warnings.Add("no commits since the item's last update: this re-uploads what is already there");
        if (plan.ChangeNote.Length > 8000) plan.Warnings.Add("change note is over 8000 characters; Steam may cut it");
        return plan;
    }

    internal static string BuildChangeNote(string? message, string head, string branch, IReadOnlyList<string> subjects)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(message)) sb.Append(message.Trim()).Append("\n\n");
        sb.Append($"Commit {head} ({branch})");
        if (subjects.Count > 0) sb.Append("\n\n").AppendJoin("\n", subjects.Select(s => "- " + s));
        return sb.ToString();
    }

    string ReadDescription(string file)
    {
        var path = Path.Combine(config.RepoDir, file);
        if (!File.Exists(path)) throw new UserException($"description file not found: {path}");
        return File.ReadAllText(path).Trim();
    }

    string StageDir(TargetConfig target)
    {
        var cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } x ? x
            : OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        var key = target.IsNew ? $"new-{Path.GetFileName(config.RepoDir)}-{target.Name}" : target.WorkshopId.ToString();
        return Path.Combine(cache, "semod", "stage", key);
    }

    void Print(PublishPlan p)
    {
        var t = p.Target;
        output.WriteLine($"Target   {t.Name}: {(t.IsNew ? "NEW Workshop item" : $"item {t.WorkshopId}")}");
        output.WriteLine($"Steam    logged in as {steam.PersonaName} ({steam.User})");
        if (p.Live is { } l)
            output.WriteLine($"Item     \"{l.Title}\", owner {l.Owner}{(l.Owner == steam.User ? " (you)" : "")}, {l.Visibility}, updated {l.Updated.ToLocalTime():yyyy-MM-dd HH:mm}");
        output.WriteLine($"Git      {p.Branch} @ {p.Head}{(p.LastTag != null ? $", last publish tag {p.LastTag}" : "")}");
        output.WriteLine($"Content  {p.SourceDir}");
        output.WriteLine($"         {p.Stage.Files.Count} files, {p.Stage.Bytes / 1048576.0:F1} MiB{(p.Stage.HasScripts ? ", with scripts" : ", no scripts")}");
        foreach (var (file, reason) in p.Stage.Dropped) output.WriteLine($"         left out: {file} ({reason})");
        output.WriteLine($"Metadata ModVersion {p.ModVersion}{(p.Live == null ? "" : p.Live.Metadata == p.Metadata ? " (same as the item's)" : " (item's metadata will change)")}");
        output.WriteLine($"Tags     {string.Join(", ", p.Tags)}{(p.Live == null ? "" : SameSet(p.Live.Tags, p.Tags) ? " (unchanged)" : $" (now: {string.Join(", ", p.Live.Tags)})")}");
        output.WriteLine($"Preview  {(p.Preview != null ? Path.GetFileName(p.Preview) : "none (keeps the item's)")}");
        output.WriteLine($"Title    {(p.Title != null ? $"\"{p.Title}\"" : "keep")}");
        output.WriteLine($"Descr.   {(p.Description != null ? $"{t.DescriptionFile} ({p.Description.Length} chars)" : "keep")}");
        output.WriteLine($"Visible  {(p.Visibility?.ToString() ?? "keep")}{(p.Live != null && p.Visibility != null && p.Visibility != p.Live.Visibility ? $" (now {p.Live.Visibility})" : "")}");
        output.WriteLine("Change note:");
        foreach (var line in p.ChangeNote.Split('\n')) output.WriteLine("  │ " + line);
        foreach (var w in p.Warnings) output.WriteLine($"  ! {w}");
    }

    // Compile the staged copy: exactly the files that would be uploaded.
    void CheckScripts(PublishPlan p, PublishOptions options)
    {
        if (!p.Stage.HasScripts) return;
        var result = ScriptReport.Run(p.Stage.Folder, output, showWarnings: false);
        if (result == null)
        {
            if (!options.SkipScriptCheck) p.Problems.Add("scripts not checked: the game is not installed here (--skip-script-check to publish anyway)");
        }
        else if (!result.Ok)
            (options.SkipScriptCheck ? p.Warnings : p.Problems).Add($"scripts do not compile in game: {result.Errors} error(s) (--skip-script-check to publish anyway)");
    }

    static bool SameSet(IEnumerable<string> a, IEnumerable<string> b) =>
        a.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(b);

    bool Confirm(PublishPlan p)
    {
        if (Console.IsInputRedirected) throw new UserException("not interactive: pass --yes to publish without asking");
        output.WriteLine();
        output.Write(p.Target.IsNew
            ? $"Create a new Workshop item \"{p.Title}\" ({p.Visibility}) and upload? [y/N] "
            : $"Upload to \"{p.Live!.Title}\" ({p.Live.Id})? [y/N] ");
        var answer = Console.ReadLine()?.Trim().ToLowerInvariant();
        return answer is "y" or "yes";
    }

    async Task<int> Execute(PublishPlan p, PublishOptions options)
    {
        var id = p.Target.WorkshopId;
        if (p.Target.IsNew)
        {
            id = await steam.CreateItem();
            // Save at once, so a failed upload does not leave an item the config does not know about.
            config.SaveWorkshopId(p.Target.Name, id);
            output.WriteLine($"Created item {id}, saved to {RepoConfig.FileName} (commit that change)");
        }

        var update = new ItemUpdate(id, p.Stage.Folder, p.Preview, p.Tags, p.Metadata, p.Visibility, p.Title, p.Description, p.ChangeNote);
        var interactive = !Console.IsOutputRedirected;
        string lastStatus = "";
        await steam.Submit(update, (status, done, total) =>
        {
            var line = total > 0 ? $"{status} {done / 1048576.0:F1} / {total / 1048576.0:F1} MiB" : status;
            if (interactive) output.Write($"\r  {line,-60}");
            else if (status != lastStatus) output.WriteLine($"  {status}");
            lastStatus = status;
        });
        if (interactive) output.WriteLine();
        output.WriteLine($"Published: {SteamSession.ItemUrl(id)}");

        try { Directory.Delete(p.Stage.Folder, recursive: true); } catch (IOException) { }

        if (!options.NoTag)
        {
            var tag = $"{p.Target.Name}/{DateTime.Now:yyyy-MM-dd-HHmm}";
            if (git.LatestTag(tag) == tag) tag = $"{p.Target.Name}/{DateTime.Now:yyyy-MM-dd-HHmmss}";
            git.Tag(tag);
            output.WriteLine($"Tagged {tag} (not pushed)");
        }
        return ExitCodes.Ok;
    }
}

internal static class ExitCodes
{
    public const int Ok = 0;
    public const int Error = 1;
    public const int Blocked = 3;
    public const int Cancelled = 4;
}
