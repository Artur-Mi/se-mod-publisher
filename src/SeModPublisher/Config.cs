using System.Text.Json;
using System.Text.Json.Nodes;

namespace SeModPublisher;

/// <summary>One Workshop item that a repo publishes to (for example "main" and its "dev" twin).</summary>
internal sealed record TargetConfig(
    string Name,
    ulong WorkshopId,
    ulong SteamIdOwner,
    IReadOnlyList<string> Branches,
    Visibility? Visibility,
    IReadOnlyList<string> Tags,
    string? Title,
    string? DescriptionFile,
    string Source)
{
    public bool IsNew => WorkshopId == 0;
}

/// <summary>
/// The repo's <c>deploy.json</c>:
/// <code>
/// { "source": "Mod",                          // optional, default "Mod"
///   "targets": {
///     "dev": { "workshopId": 1000000002, "steamIdOwner": "7656...", "branch": "dev",   // or ["dev", "feature/*"]
///              "visibility": "Unlisted", "tags": ["Other"], "title": "...", "description": "docs/workshop.bbcode",
///              "source": "Mod", "folder": "Name in the game's Mods folder (used by deploy scripts, ignored here)" } } }
/// </code>
/// </summary>
internal sealed class RepoConfig
{
    public const string FileName = "deploy.json";

    public required string RepoDir { get; init; }
    public required string FilePath { get; init; }
    public required IReadOnlyDictionary<string, TargetConfig> Targets { get; init; }

    public static RepoConfig Load(string repoDir)
    {
        var path = Path.Combine(repoDir, FileName);
        if (!File.Exists(path)) throw new UserException($"{FileName} not found in {repoDir}");
        return Parse(repoDir, path, File.ReadAllText(path));
    }

    internal static RepoConfig Parse(string repoDir, string path, string json)
    {
        JsonNode root;
        try { root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!; }
        catch (JsonException e) { throw new UserException($"{path}: {e.Message}"); }

        var defaultSource = (string?)root["source"] ?? "Mod";
        if (root["targets"] is not JsonObject targets || targets.Count == 0) throw new UserException($"{path}: no \"targets\"");

        var result = new Dictionary<string, TargetConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, node) in targets)
        {
            if (node is not JsonObject t) throw new UserException($"{path}: target \"{name}\" is not an object");
            string where = $"{path}: targets.{name}";
            result[name] = new TargetConfig(
                name,
                ReadId(t["workshopId"], $"{where}.workshopId"),
                ReadId(t["steamIdOwner"], $"{where}.steamIdOwner"),
                ReadBranches(t["branch"] ?? t["branches"], $"{where}.branch"),
                t["visibility"] is { } v ? VisibilityNames.Parse((string)v!, $"{where}.visibility") : null,
                t["tags"] is JsonArray a ? a.Select(x => (string)x!).ToList() : [],
                (string?)t["title"],
                (string?)t["description"],
                (string?)t["source"] ?? defaultSource);
        }
        return new RepoConfig { RepoDir = repoDir, FilePath = path, Targets = result };
    }

    /// <summary>
    /// The target that publishes from <paramref name="branch"/>: an exact branch name beats a pattern, and a pattern
    /// beats a target without "branch" (any branch). Ties are an error that names the candidates.
    /// </summary>
    public TargetConfig ForBranch(string branch)
    {
        static int Rank(TargetConfig t, string b) =>
            t.Branches.Count == 0 ? 1
            : t.Branches.Any(p => !BranchPatterns.IsPattern(p) && p == b) ? 3
            : t.Branches.Any(p => BranchPatterns.IsPattern(p) && BranchPatterns.Matches(p, b)) ? 2
            : 0;
        var ranked = Targets.Values.Select(t => (t, rank: Rank(t, branch))).Where(x => x.rank > 0).ToList();
        if (ranked.Count == 0)
            throw new UserException($"no target publishes from branch \"{branch}\": name one ({string.Join(", ", Targets.Values.Select(t => $"{t.Name}: {(t.Branches.Count == 0 ? "any" : string.Join(", ", t.Branches))}"))})");
        var best = ranked.Max(x => x.rank);
        var top = ranked.Where(x => x.rank == best).Select(x => x.t.Name).ToList();
        if (top.Count > 1)
            throw new UserException($"branch \"{branch}\" matches several targets ({string.Join(", ", top)}): name the one to publish");
        return Targets[top[0]];
    }

    public TargetConfig Get(string name) =>
        Targets.TryGetValue(name, out var t) ? t
        : throw new UserException($"no target \"{name}\" in {FilePath} (have: {string.Join(", ", Targets.Keys)})");

    /// <summary>Writes a newly created item's ID back, keeping the rest of the file as it is.</summary>
    public void SaveWorkshopId(string target, ulong id)
    {
        var text = File.ReadAllText(FilePath);
        var root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
        var t = root["targets"]!.AsObject().First(kv => string.Equals(kv.Key, target, StringComparison.OrdinalIgnoreCase)).Value!;
        t["workshopId"] = id;
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        File.WriteAllText(FilePath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings(newline) + newline);
    }

    static IReadOnlyList<string> ReadBranches(JsonNode? node, string where)
    {
        if (node is null) return [];
        var list = node is JsonArray a ? a.Select(x => x?.GetValueKind() == JsonValueKind.String ? (string)x! : null).ToList() : [node.GetValueKind() == JsonValueKind.String ? (string)node! : null];
        if (list.Any(b => string.IsNullOrWhiteSpace(b))) throw new UserException($"{where}: a branch name or pattern (\"dev\", \"feature/*\"), or a list of them");
        return list.Select(b => b!.Trim()).ToList();
    }

    static ulong ReadId(JsonNode? node, string where)
    {
        if (node is null) return 0;
        var v = node.AsValue();
        if (v.TryGetValue<ulong>(out var n)) return n;
        if (v.TryGetValue<string>(out var s) && (s.Length == 0 || ulong.TryParse(s, out n))) return s.Length == 0 ? 0 : n;
        throw new UserException($"{where}: not a Steam ID: {node.ToJsonString()}");
    }
}

/// <summary>Branch names with <c>*</c> (any characters, "/" included) and <c>?</c> (one character).</summary>
internal static class BranchPatterns
{
    /// <summary>No patterns means any branch.</summary>
    public static bool Matches(IReadOnlyList<string> patterns, string branch) =>
        patterns.Count == 0 || patterns.Any(p => Matches(p, branch));

    public static bool Matches(string pattern, string branch) =>
        System.Text.RegularExpressions.Regex.IsMatch(branch,
            "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$");

    public static bool IsPattern(string pattern) => pattern.IndexOfAny(['*', '?']) >= 0;

    public static string Describe(IReadOnlyList<string> patterns) =>
        patterns.Count == 1 ? $"\"{patterns[0]}\"" : "one of " + string.Join(", ", patterns.Select(p => $"\"{p}\""));
}

internal enum Visibility { Public, FriendsOnly, Private, Unlisted }

internal static class VisibilityNames
{
    public static Visibility Parse(string s, string where) => s.Trim().ToLowerInvariant() switch
    {
        "public" => Visibility.Public,
        "friends" or "friendsonly" => Visibility.FriendsOnly,
        "private" => Visibility.Private,
        "unlisted" => Visibility.Unlisted,
        _ => throw new UserException($"{where}: unknown visibility \"{s}\" (Public, FriendsOnly, Private, Unlisted)"),
    };
}

/// <summary>An error to report to the user as one line, without a stack trace.</summary>
internal sealed class UserException(string message) : Exception(message);
