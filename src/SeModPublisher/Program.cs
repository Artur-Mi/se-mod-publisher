using System.CommandLine;
using SeModPublisher;

var repoOption = new Option<DirectoryInfo?>("--repo", "-C")
{
    Description = $"Mod repository (default: the nearest folder upwards holding {RepoConfig.FileName})",
    Recursive = true,
};

var targetArg = new Argument<string?>("target")
{
    Description = $"Target name from {RepoConfig.FileName}, e.g. main or dev (default: the target whose branch you are on)",
    Arity = ArgumentArity.ZeroOrOne,
};
var dryRun = new Option<bool>("--dry-run", "-n") { Description = "Check and show everything, upload nothing" };
var yes = new Option<bool>("--yes", "-y") { Description = "Do not ask for confirmation" };
var message = new Option<string?>("--message", "-m") { Description = "Text put above the commit list in the change note" };
var allowDirty = new Option<bool>("--allow-dirty") { Description = "Publish even with uncommitted changes in the mod folder" };
var anyBranch = new Option<bool>("--any-branch") { Description = "Publish from a branch other than the target's" };
var noTag = new Option<bool>("--no-tag") { Description = "Do not create the <target>/<date> git tag after publishing" };
var skipCheck = new Option<bool>("--skip-script-check") { Description = "Publish even if the scripts do not compile (or the game is not installed)" };

var publish = new Command("publish", "Upload the mod to a target's Workshop item (creates the item when it has no workshopId)")
{
    targetArg, dryRun, yes, message, allowDirty, anyBranch, noTag, skipCheck,
};
publish.SetAction((parse, _) => Run(parse, async (config, steam) =>
    await new Publisher(config, steam, Console.Out).Publish(parse.GetValue(targetArg), new PublishOptions(
        parse.GetValue(dryRun), parse.GetValue(yes), parse.GetValue(message),
        parse.GetValue(allowDirty), parse.GetValue(anyBranch), parse.GetValue(noTag), parse.GetValue(skipCheck)))));

var status = new Command("status", "Show the Steam account and every target's Workshop item");
status.SetAction((parse, _) => Run(parse, (config, steam) => Status.Show(config, steam, Console.Out)));

var checkTarget = new Argument<string?>("target") { Description = "Target whose source folder to check (default: the current branch's target)", Arity = ArgumentArity.ZeroOrOne };
var warnings = new Option<bool>("--warnings", "-w") { Description = "Also list compiler warnings" };
var check = new Command("check", "Compile the mod's scripts like the game does (Mod API whitelist, C# 6); needs the game installed, not Steam")
{
    checkTarget, warnings,
};
check.SetAction(parse =>
{
    try
    {
        var config = RepoConfig.Load(FindRepo(parse.GetValue(repoOption)));
        var name = parse.GetValue(checkTarget);
        var git = new Git(config.RepoDir);
        var source = name != null ? config.Get(name).Source
            : git.IsRepo() && TryForBranch(config, git.Branch()) is { } t ? t.Source
            : config.Targets.Values.First().Source;
        var folder = Path.GetFullPath(Path.Combine(config.RepoDir, source));
        if (!Directory.Exists(folder)) throw new UserException($"mod folder not found: {folder}");
        Console.WriteLine($"Content  {folder}");
        var result = ScriptReport.Run(folder, Console.Out, parse.GetValue(warnings));
        return result == null ? ExitCodes.Error : result.Ok ? ExitCodes.Ok : ExitCodes.Blocked;
    }
    catch (UserException e)
    {
        Console.Error.WriteLine($"error: {e.Message}");
        return ExitCodes.Error;
    }
});

var initSource = new Option<string?>("--source") { Description = "The mod folder, relative to the repo (default: found: Mod/, or the repo itself)" };
var initDev = new Option<bool>("--dev") { Description = "Also add a dev target: a new Unlisted \"<title> (Dev)\" item published from branch dev" };
var initForce = new Option<bool>("--force") { Description = "Replace an existing deploy.json" };
var init = new Command("init", $"Write a first {RepoConfig.FileName} for the mod repo here, from modinfo.sbmi and Steam (uploads nothing)")
{
    initSource, initDev, initForce,
};
init.SetAction(async (parse, _) =>
{
    try
    {
        var dir = parse.GetValue(repoOption) is { } d ? d.FullName : Environment.CurrentDirectory;
        if (!Directory.Exists(dir)) throw new UserException($"folder not found: {dir}");
        return await Init.Run(dir, new InitOptions(parse.GetValue(initSource), parse.GetValue(initDev), parse.GetValue(initForce)), Console.Out);
    }
    catch (UserException e)
    {
        Console.Error.WriteLine($"error: {e.Message}");
        return ExitCodes.Error;
    }
});

var root = new RootCommand("Publish Space Engineers mods to the Steam Workshop through the running Steam client (no credentials).")
{
    repoOption, init, publish, check, status,
};
return await root.Parse(args).InvokeAsync();

async Task<int> Run(ParseResult parse, Func<RepoConfig, SteamSession, Task<int>> action)
{
    try
    {
        var config = RepoConfig.Load(FindRepo(parse.GetValue(repoOption)));
        using var steam = SteamSession.Open();
        return await action(config, steam);
    }
    catch (UserException e)
    {
        Console.Error.WriteLine($"error: {e.Message}");
        return ExitCodes.Error;
    }
}

static TargetConfig? TryForBranch(RepoConfig config, string branch)
{
    try { return config.ForBranch(branch); }
    catch (UserException) { return null; }
}

static string FindRepo(DirectoryInfo? given)
{
    if (given != null)
    {
        if (!given.Exists) throw new UserException($"folder not found: {given.FullName}");
        return given.FullName;
    }
    for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir != null; dir = dir.Parent)
        if (File.Exists(Path.Combine(dir.FullName, RepoConfig.FileName))) return dir.FullName;
    throw new UserException($"no {RepoConfig.FileName} here or in any parent folder (use --repo)");
}
