using System.Security;
using System.Xml.Linq;

namespace SeModPublisher;

/// <summary>
/// What the game does to a mod folder before upload (MyWorkshop.PublishItemBlocking / CheckModFolder /
/// CheckAndFixModMetadata in the decompiled client, SE_VERSION 1211019).
/// </summary>
internal static class ModContent
{
    // MyWorkshop.m_ignoredExecutableExtensions
    public static readonly IReadOnlySet<string> IgnoredExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".action", ".apk", ".app", ".bat", ".bin", ".cmd", ".com", ".command", ".cpl", ".csh", ".dll", ".exe",
        ".gadget", ".inf1", ".ins", ".inx", ".ipa", ".isu", ".job", ".jse", ".ksh", ".lnk", ".msc", ".msi", ".msp",
        ".mst", ".osx", ".out", ".pif", ".paf", ".prg", ".ps1", ".reg", ".rgs", ".run", ".sct", ".shb", ".shs", ".so",
        ".u3p", ".vb", ".vbe", ".vbs", ".vbscript", ".workflow", ".ws", ".wsf", ".suo",
    };

    // The game's ignored path for mods.
    static readonly HashSet<string> IgnoredFiles = new(StringComparer.OrdinalIgnoreCase) { "modinfo.sbmi" };

    // Not mod content; the game would upload them, but a .git folder also breaks its temp cleanup.
    static readonly HashSet<string> IgnoredFolders = new(StringComparer.OrdinalIgnoreCase) { ".git", ".vs", ".idea", ".vscode" };

    public const string MetadataFile = "metadata.mod";
    public const string DefaultModVersion = "1.0";

    public sealed record StageResult(string Folder, IReadOnlyList<string> Files, IReadOnlyList<(string File, string Reason)> Dropped, long Bytes)
    {
        public bool HasScripts => Files.Any(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
    }

    public static string? DropReason(string relativePath)
    {
        var parts = relativePath.Split('/', '\\');
        if (parts[..^1].FirstOrDefault(IgnoredFolders.Contains) is { } folder) return $"{folder} folder";
        if (IgnoredFiles.Contains(parts[^1])) return "never uploaded by the game";
        if (IgnoredExtensions.Contains(Path.GetExtension(parts[^1]))) return "blocked extension";
        return null;
    }

    /// <summary>Copies the mod to a fresh folder, leaving out what the game leaves out, and adds metadata.mod if missing.</summary>
    public static StageResult Stage(string source, string stage, string modVersion)
    {
        if (!Directory.Exists(source)) throw new UserException($"mod folder not found: {source}");
        if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        Directory.CreateDirectory(stage);

        var files = new List<string>();
        var dropped = new List<(string, string)>();
        long bytes = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
        foreach (var file in Directory.EnumerateFiles(source, "*", options).Order(StringComparer.Ordinal))
        {
            var rel = Path.GetRelativePath(source, file).Replace('\\', '/');
            if (DropReason(rel) is { } reason) { dropped.Add((rel, reason)); continue; }
            var dest = Path.Combine(stage, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
            File.SetAttributes(dest, FileAttributes.Normal);
            files.Add(rel);
            bytes += new FileInfo(dest).Length;
        }

        if (!files.Contains(MetadataFile, StringComparer.OrdinalIgnoreCase))
        {
            File.WriteAllText(Path.Combine(stage, MetadataFile), SerializeMetadata(modVersion));
            files.Add(MetadataFile);
        }
        return new StageResult(stage, files, dropped, bytes);
    }

    public static string ReadModVersion(string modFolder)
    {
        var path = Path.Combine(modFolder, MetadataFile);
        if (!File.Exists(path)) return DefaultModVersion;
        try
        {
            var v = XDocument.Load(path).Root?.Element("ModVersion")?.Value?.Trim();
            return string.IsNullOrEmpty(v) ? DefaultModVersion : v;
        }
        catch (System.Xml.XmlException e) { throw new UserException($"{path}: {e.Message}"); }
    }

    /// <summary>
    /// The Workshop item metadata string: what XmlSerializer writes for ModMetadataFile into a StringWriter on
    /// Windows (UTF-16 declaration, CRLF). Matches what items published by the game hold.
    /// </summary>
    public static string SerializeMetadata(string modVersion) =>
        "<?xml version=\"1.0\" encoding=\"utf-16\"?>\r\n" +
        "<ModMetadata xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">\r\n" +
        $"  <ModVersion>{SecurityElement.Escape(modVersion)}</ModVersion>\r\n" +
        "</ModMetadata>";

    public const string ModTag = "mod";
    public const string NoScriptsTag = "NoScripts";

    /// <summary>The target's tags plus "mod", plus "NoScripts" when there is no .cs file.</summary>
    public static IReadOnlyList<string> BuildTags(IEnumerable<string> configured, bool hasScripts)
    {
        var tags = configured.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToList();
        tags.RemoveAll(t => t.Equals(NoScriptsTag, StringComparison.OrdinalIgnoreCase) || t.Equals(ModTag, StringComparison.OrdinalIgnoreCase));
        tags.Add(ModTag);
        if (!hasScripts) tags.Add(NoScriptsTag);
        return tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The game's preview: the first of thumb.png, thumb.jpg in the mod root.</summary>
    public static string? FindPreview(string modFolder) =>
        new[] { "thumb.png", "thumb.jpg" }.Select(n => Path.Combine(modFolder, n)).FirstOrDefault(File.Exists);
}
