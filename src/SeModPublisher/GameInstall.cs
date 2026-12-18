using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

namespace SeModPublisher;

/// <summary>The installed Space Engineers client: its Bin64 folder and version.</summary>
internal sealed record GameInstall(string Bin64, int SeVersion)
{
    const string GameDll = "SpaceEngineers.Game.dll";

    /// <summary>1211019 → 1.211.019, as MyVersion does.</summary>
    public int Major => SeVersion / 1000000;
    public int Minor => SeVersion / 1000 % 1000;
    public int Build => SeVersion % 1000;
    public string Label => $"{Major}.{Minor:000}.{Build:000}";

    /// <summary>From <c>SE_BIN64</c>, else every Steam library that has app 244850.</summary>
    public static GameInstall? Find()
    {
        if (Environment.GetEnvironmentVariable("SE_BIN64") is { Length: > 0 } env)
        {
            if (!File.Exists(Path.Combine(env, GameDll))) throw new UserException($"SE_BIN64={env} has no {GameDll}");
            return Load(env);
        }
        foreach (var library in SteamLibraries())
        {
            var bin64 = Path.Combine(library, "steamapps", "common", "SpaceEngineers", "Bin64");
            if (File.Exists(Path.Combine(bin64, GameDll))) return Load(bin64);
        }
        return null;
    }

    public static GameInstall Load(string bin64) => new(Path.GetFullPath(bin64), ReadSeVersion(Path.Combine(bin64, GameDll)));

    /// <summary>
    /// The game's user data folders (the ones holding Mods): SE_DATA_DIR, the native Linux one, Proton prefixes in every
    /// Steam library, %AppData% on Windows.
    /// </summary>
    public static IEnumerable<string> DataFolders()
    {
        var found = new List<string>();
        if (Environment.GetEnvironmentVariable("SE_DATA_DIR") is { Length: > 0 } env) found.Add(env);
        if (OperatingSystem.IsWindows())
            found.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers"));
        else
        {
            found.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "SpaceEngineers"));
            foreach (var lib in SteamLibraries())
                found.Add(Path.Combine(lib, "steamapps", "compatdata", "244850", "pfx", "drive_c", "users", "steamuser", "AppData", "Roaming", "SpaceEngineers"));
        }
        return found.Where(d => Directory.Exists(Path.Combine(d, "Mods"))).Distinct();
    }

    static IEnumerable<string> SteamLibraries()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = OperatingSystem.IsWindows()
            ? new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam"),
            }
            : new[]
            {
                Path.Combine(home, ".local/share/Steam"),
                Path.Combine(home, ".steam/steam"),
                Path.Combine(home, ".var/app/com.valvesoftware.Steam/.local/share/Steam"),
            };
        var seen = new HashSet<string>();
        foreach (var root in roots)
        {
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;
            var paths = Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\"").Select(m => m.Groups[1].Value.Replace("\\\\", "\\"));
            foreach (var p in paths.Prepend(root))
                if (seen.Add(Path.GetFullPath(p))) yield return p;
        }
    }

    /// <summary>Reads <c>SpaceEngineersGame.SE_VERSION</c>, a const int, from the assembly's metadata.</summary>
    internal static int ReadSeVersion(string dll)
    {
        using var pe = new PEReader(File.OpenRead(dll));
        var md = pe.GetMetadataReader();
        foreach (var th in md.TypeDefinitions)
        {
            var type = md.GetTypeDefinition(th);
            if (md.GetString(type.Name) != "SpaceEngineersGame") continue;
            foreach (var fh in type.GetFields())
            {
                var field = md.GetFieldDefinition(fh);
                if (md.GetString(field.Name) != "SE_VERSION") continue;
                var constant = md.GetConstant(field.GetDefaultValue());
                return md.GetBlobReader(constant.Value).ReadInt32();
            }
        }
        throw new UserException($"cannot read the game version from {dll}");
    }
}
