using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SeModPublisher;

internal sealed record InitOptions(string? Source, bool Dev, bool Force);

/// <summary>What modinfo.sbmi says: the game writes it when it publishes (MyObjectBuilder_ModInfo).</summary>
internal sealed record ModInfo(ulong Owner, ulong WorkshopId)
{
    public static ModInfo? Read(string modFolder)
    {
        var path = Path.Combine(modFolder, "modinfo.sbmi");
        if (!File.Exists(path)) return null;
        XDocument doc;
        try { doc = XDocument.Load(path); }
        catch (System.Xml.XmlException e) { throw new UserException($"{path}: {e.Message}"); }
        var root = doc.Root!;
        ulong Id(string? s) => ulong.TryParse(s?.Trim(), out var v) ? v : 0;
        // WorkshopIds holds one entry per service (Steam, mod.io); the old WorkshopId field is the Steam one.
        var steamId = root.Element("WorkshopIds")?.Elements("WorkshopId")
            .Where(w => string.Equals(w.Element("ServiceName")?.Value?.Trim(), "Steam", StringComparison.OrdinalIgnoreCase))
            .Select(w => Id(w.Element("Id")?.Value)).FirstOrDefault(i => i != 0) ?? 0;
        if (steamId == 0) steamId = Id(root.Element("WorkshopId")?.Value);
        return new ModInfo(Id(root.Element("SteamIDOwner")?.Value), steamId);
    }
}

/// <summary>A Workshop item that may be this mod, and where it was seen.</summary>
internal sealed record Candidate(ulong Id, ulong Owner, string From, string? FolderName, WorkshopItem? Item)
{
    public string Name => Item?.Title ?? FolderName ?? Id.ToString();
    public bool IsDev => Init.LooksDev(Item?.Title) || Init.LooksDev(FolderName);
}

/// <summary>
/// <c>semod init</c>: writes a first deploy.json for a mod repo. Finds the mod's Workshop items in the repo's
/// modinfo.sbmi, in the game's Mods folder (a link to this mod, or a folder of the same name) and among the logged-in
/// account's published items (same title); ones named "dev" become the dev target.
/// </summary>
internal static class Init
{
    /// <summary>A mod folder has content the game reads, or files the game writes.</summary>
    internal static bool LooksLikeMod(string dir) =>
        Directory.Exists(Path.Combine(dir, "Data")) || File.Exists(Path.Combine(dir, "modinfo.sbmi")) || File.Exists(Path.Combine(dir, ModContent.MetadataFile));

    static readonly Regex DevWord = new(@"(?i)(^|[^a-z])dev([^a-z]|$)");
    internal static bool LooksDev(string? name) => name != null && DevWord.IsMatch(name);

    /// <summary>"Vulcao - Volcano (Dev)", "vulcao-volcano-dev" and "Vulcao---Volcano" all give "vulcaovolcano".</summary>
    internal static string Normalize(string name) =>
        Regex.Replace(DevWord.Replace(name.ToLowerInvariant(), " "), "[^a-z0-9]", "");

    internal static string FindSource(string repoDir, string? given)
    {
        if (given != null)
        {
            var full = Path.GetFullPath(Path.Combine(repoDir, given));
            if (!Directory.Exists(full)) throw new UserException($"mod folder not found: {full}");
            if (!LooksLikeMod(full)) throw new UserException($"{full} has no Data folder, modinfo.sbmi or metadata.mod: is it a mod?");
            return Path.GetRelativePath(repoDir, full).Replace('\\', '/');
        }
        if (LooksLikeMod(Path.Combine(repoDir, "Mod"))) return "Mod";
        if (LooksLikeMod(repoDir)) return ".";

        var found = Directory.EnumerateDirectories(repoDir, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2 })
            .Where(d => !Path.GetRelativePath(repoDir, d).Split(Path.DirectorySeparatorChar).Any(p => p.StartsWith('.')))
            .Where(d => File.Exists(Path.Combine(d, "modinfo.sbmi")) || File.Exists(Path.Combine(d, ModContent.MetadataFile)))
            .Select(d => Path.GetRelativePath(repoDir, d).Replace('\\', '/'))
            .Order(StringComparer.Ordinal).ToList();
        return found.Count switch
        {
            0 => throw new UserException($"no mod folder found in {repoDir} (looked for Mod/, Data/, modinfo.sbmi): pass --source <folder>"),
            1 => found[0],
            _ => throw new UserException($"several mods here ({string.Join(", ", found)}): each mod needs its own deploy.json, "
                + "so run init in each mod's own repo or folder, or pass --source <folder>"),
        };
    }

    /// <summary>Names the mod may go by: the repo folder, and the mod folder unless it is just "Mod".</summary>
    internal static IReadOnlyList<string> ModNames(string repoDir, string source)
    {
        var names = new List<string> { Path.GetFileName(Path.GetFullPath(repoDir)) };
        var folder = Path.GetFileName(Path.GetFullPath(Path.Combine(repoDir, source)));
        if (source != "." && !folder.Equals("Mod", StringComparison.OrdinalIgnoreCase)) names.Add(folder);
        return names.Select(Normalize).Where(n => n.Length > 0).Distinct().ToList();
    }

    /// <summary>Workshop IDs from the repo's modinfo.sbmi and from the game's Mods folders.</summary>
    internal static List<(ulong Id, ulong Owner, string From, string? FolderName)> LocalIds(
        string repoDir, string source, IEnumerable<string> dataFolders)
    {
        var modFolder = Path.GetFullPath(Path.Combine(repoDir, source));
        var names = ModNames(repoDir, source);
        var result = new List<(ulong, ulong, string, string?)>();
        if (ModInfo.Read(modFolder) is { WorkshopId: not 0 } own) result.Add((own.WorkshopId, own.Owner, "the repo's modinfo.sbmi", null));

        foreach (var data in dataFolders)
        {
            var mods = Path.Combine(data, "Mods");
            foreach (var entry in Directory.EnumerateDirectories(mods))
            {
                var name = Path.GetFileName(entry);
                var target = new DirectoryInfo(entry).ResolveLinkTarget(returnFinalTarget: true)?.FullName;
                var linked = target != null && Path.GetFullPath(target).TrimEnd('/', '\\') == modFolder.TrimEnd('/', '\\');
                if (!linked && !names.Contains(Normalize(name))) continue;
                if (ModInfo.Read(entry) is { WorkshopId: not 0 } info)
                    result.Add((info.WorkshopId, info.Owner, $"Mods/{name}{(linked ? " (links here)" : "")}", name));
            }
        }
        return result;
    }

    internal sealed record Plan(JsonObject Json, List<string> Notes);

    /// <summary>Picks main and dev from the candidates (first seen wins) and writes the config.</summary>
    internal static Plan Build(string repoDir, string source, InitOptions options, ulong? steamUser,
        IReadOnlyList<Candidate> candidates, IReadOnlyList<string> branches)
    {
        var notes = new List<string>();
        var modFolder = Path.GetFullPath(Path.Combine(repoDir, source));
        var fallbackTitle = source == "." || Path.GetFileName(modFolder).Equals("Mod", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileName(Path.GetFullPath(repoDir)) : Path.GetFileName(modFolder);
        var mainBranch = branches.Contains("main") ? "main" : branches.Contains("master") ? "master" : branches.FirstOrDefault() ?? "main";

        var unique = candidates.GroupBy(c => c.Id).Select(g => g.First() with { From = string.Join(", ", g.Select(c => c.From).Distinct()) }).ToList();
        var main = unique.FirstOrDefault(c => !c.IsDev);
        var dev = unique.FirstOrDefault(c => c.IsDev);
        foreach (var c in unique.Where(c => c != main && c != dev))
            notes.Add($"also found item {c.Id} \"{c.Name}\" ({c.From}): not used; add a target for it if it is this mod");

        var targets = new JsonObject();
        string title;
        if (main != null)
        {
            targets["main"] = Existing(main, mainBranch, notes, "main");
            title = main.Item?.Title ?? fallbackTitle;
        }
        else
        {
            title = dev?.Item?.Title is { } dt ? Regex.Replace(dt, @"(?i)[\s\-_]*[\(\[]?\bdev\b[\)\]]?", "").Trim() : fallbackTitle;
            if (title.Length == 0) title = fallbackTitle;
            var owner = steamUser ?? 0;
            var created = new JsonObject();
            if (owner != 0) created["steamIdOwner"] = owner.ToString();
            created["branch"] = mainBranch;
            created["title"] = title;
            created["visibility"] = nameof(Visibility.Private);
            targets["main"] = created;
            notes.Add($"main: NO existing item found, so the first `semod publish main` creates a new Private item \"{title}\". "
                + "If the mod is already on the Workshop (another account, another name), put its ID in main.workshopId first");
        }

        if (dev != null)
            targets["dev"] = Existing(dev, "dev", notes, "dev");
        else if (options.Dev)
        {
            var created = new JsonObject { ["branch"] = "dev", ["title"] = $"{title} (Dev)", ["visibility"] = nameof(Visibility.Unlisted) };
            if (steamUser is { } u) created["steamIdOwner"] = u.ToString();
            targets["dev"] = created;
            notes.Add($"dev: a new Unlisted item \"{title} (Dev)\" is created by the first `semod publish dev`");
        }
        if (targets["dev"] != null && !branches.Contains("dev")) notes.Add("dev publishes from branch dev, which does not exist yet: git switch -c dev");

        if (!File.Exists(Path.Combine(modFolder, "thumb.png")) && !File.Exists(Path.Combine(modFolder, "thumb.jpg")))
            notes.Add($"no thumb.png or thumb.jpg in {source}: new items will have no preview image");
        return new Plan(new JsonObject { ["source"] = source, ["targets"] = targets }, notes);
    }

    static JsonObject Existing(Candidate c, string branch, List<string> notes, string target)
    {
        var owner = c.Item?.Owner ?? c.Owner;
        var o = new JsonObject { ["workshopId"] = c.Id };
        if (owner != 0) o["steamIdOwner"] = owner.ToString();
        o["branch"] = branch;
        notes.Add(c.Item != null
            ? $"{target}: item {c.Id} \"{c.Item.Title}\" ({c.Item.Visibility}), found in {c.From}"
            : $"{target}: item {c.Id} found in {c.From}, not confirmed on Steam (Steam not running, or the item is private to another account)");
        return o;
    }

    public static async Task<int> Run(string repoDir, InitOptions options, TextWriter output)
    {
        var path = Path.Combine(repoDir, RepoConfig.FileName);
        if (File.Exists(path) && !options.Force) throw new UserException($"{path} already exists (--force to replace it)");

        var git = new Git(repoDir);
        if (!git.IsRepo()) throw new UserException($"{repoDir} is not a git repository: run git init first");
        var source = FindSource(repoDir, options.Source);
        var branches = git.LocalBranches();
        var local = LocalIds(repoDir, source, GameInstall.DataFolders());

        SteamSession? steam = null;
        try { steam = SteamSession.Open(); }
        catch (UserException e) { output.WriteLine($"Steam not reachable ({e.Message}): using local files only"); }

        try
        {
            var candidates = new List<Candidate>();
            if (steam != null)
            {
                var items = await steam.GetItems(local.Select(l => l.Id).Distinct().ToList());
                candidates.AddRange(local.Select(l => new Candidate(l.Id, l.Owner, l.From, l.FolderName, items.GetValueOrDefault(l.Id))));
                var names = ModNames(repoDir, source).Concat(items.Values.Select(i => Normalize(i.Title))).ToHashSet();
                foreach (var mine in await steam.GetMyItems())
                    if (names.Contains(Normalize(mine.Title)))
                        candidates.Add(new Candidate(mine.Id, mine.Owner, "your published items (same title)", null, mine));
            }
            else
                candidates.AddRange(local.Select(l => new Candidate(l.Id, l.Owner, l.From, l.FolderName, null)));

            var plan = Build(repoDir, source, options, steam?.User, candidates, branches);
            var text = plan.Json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
            File.WriteAllText(path, text);

            output.WriteLine($"Wrote {path}:");
            foreach (var line in text.TrimEnd().Split('\n')) output.WriteLine("  " + line);
            foreach (var n in plan.Notes) output.WriteLine($"  - {n}");
            output.WriteLine();
            output.WriteLine("Next: check it, commit it, then `semod status`, `semod check`, `semod publish main --dry-run`.");
            output.WriteLine("Targets, branches (names, patterns like \"feature/*\", or lists) and options: see the README.");
            return ExitCodes.Ok;
        }
        finally { steam?.Dispose(); }
    }
}
