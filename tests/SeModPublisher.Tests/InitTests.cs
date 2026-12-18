using System.Text.Json.Nodes;
using SeModPublisher;

namespace SeModPublisher.Tests;

public class InitTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("semod-test-").FullName;
    public void Dispose() => Directory.Delete(root, recursive: true);

    [Theory]
    [InlineData("Vulcao - Volcano (Dev)", "vulcaovolcano")]
    [InlineData("Vulcao---Volcano", "vulcaovolcano")]
    [InlineData("LauncherX-dev", "launcherx")]
    [InlineData("missil-misterplace-dev", "missilmisterplace")]
    [InlineData("Developer Tools", "developertools")]
    public void Normalize_ignores_case_punctuation_and_dev(string name, string expected) =>
        Assert.Equal(expected, Init.Normalize(name));

    [Theory]
    [InlineData("LauncherX-dev", true)]
    [InlineData("Vulcao - Volcano (Dev)", true)]
    [InlineData("build-misterplace-dev", true)]
    [InlineData("Developer Tools", false)]
    [InlineData("Devastator", false)]
    [InlineData(null, false)]
    public void LooksDev(string? name, bool expected) => Assert.Equal(expected, Init.LooksDev(name));

    [Fact]
    public void ModInfo_prefers_the_Steam_entry()
    {
        Write("Mod/modinfo.sbmi", """
            <?xml version="1.0"?>
            <MyObjectBuilder_ModInfo>
              <SteamIDOwner>76561190000000001</SteamIDOwner>
              <WorkshopId>0</WorkshopId>
              <WorkshopIds>
                <WorkshopId><Id>77</Id><ServiceName>mod.io</ServiceName></WorkshopId>
                <WorkshopId><Id>1000000001</Id><ServiceName>Steam</ServiceName></WorkshopId>
              </WorkshopIds>
            </MyObjectBuilder_ModInfo>
            """);
        Assert.Equal(new ModInfo(76561190000000001, 1000000001), ModInfo.Read(Path.Combine(root, "Mod")));
        Write("Old/modinfo.sbmi", "<MyObjectBuilder_ModInfo><SteamIDOwner>5</SteamIDOwner><WorkshopId>42</WorkshopId></MyObjectBuilder_ModInfo>");
        Assert.Equal(new ModInfo(5, 42), ModInfo.Read(Path.Combine(root, "Old")));
    }

    [Fact]
    public void FindSource_prefers_Mod_then_the_repo_then_a_single_mod_below()
    {
        Write("repo1/Mod/Data/x.sbc", "");
        Assert.Equal("Mod", Init.FindSource(Path.Combine(root, "repo1"), null));
        Write("repo2/Data/x.sbc", "");
        Assert.Equal(".", Init.FindSource(Path.Combine(root, "repo2"), null));
        Write("repo3/A/Mod/metadata.mod", "");
        Assert.Equal("A/Mod", Init.FindSource(Path.Combine(root, "repo3"), null));
        Write("repo3/B/Mod/modinfo.sbmi", "<x/>");
        Assert.Contains("several mods", Assert.Throws<UserException>(() => Init.FindSource(Path.Combine(root, "repo3"), null)).Message);
        Assert.Equal("B/Mod", Init.FindSource(Path.Combine(root, "repo3"), "B/Mod"));
    }

    [Fact]
    public void LocalIds_finds_the_mod_in_the_games_Mods_folder_by_link_or_name()
    {
        var repo = Path.Combine(root, "My-Mod");
        Write("My-Mod/Mod/Data/x.sbc", "");
        Write("data/Mods/My Mod/modinfo.sbmi", Sbmi(1000000001));
        Write("data/Mods/My Mod (Dev)/modinfo.sbmi", Sbmi(1000000002));
        Write("data/Mods/Other/modinfo.sbmi", Sbmi(1000000003));
        Write("My-Mod/Mod/modinfo.sbmi", Sbmi(1000000004));
        Directory.CreateSymbolicLink(Path.Combine(root, "data/Mods/linked-under-another-name"), Path.Combine(repo, "Mod"));

        var ids = Init.LocalIds(repo, "Mod", [Path.Combine(root, "data")]).Select(l => l.Id).ToList();
        // the repo's own file, then the Mods entries; the link reads the repo's file again
        Assert.Equal([1000000004UL, 1000000001, 1000000002, 1000000004], ids.Take(1).Concat(ids.Skip(1).Order()));
        Assert.DoesNotContain(1000000003UL, ids);
    }

    [Fact]
    public void Build_uses_found_items_and_sorts_out_dev()
    {
        var c = new List<Candidate>
        {
            new(2, 22, "Mods/My Mod (Dev)", "My Mod (Dev)", null),
            new(1, 11, "Mods/My Mod", "My Mod", null),
            new(1, 11, "your published items (same title)", null, null),
            new(3, 33, "your published items (same title)", "My Mod old", null),
        };
        var plan = Init.Build(root, ".", new InitOptions(null, Dev: true, Force: false), steamUser: 22, c, ["master", "dev"]);
        var t = plan.Json["targets"]!;
        Assert.Equal(1UL, t["main"]!["workshopId"]!.GetValue<ulong>());
        Assert.Equal("11", (string?)t["main"]!["steamIdOwner"]);
        Assert.Equal("master", (string?)t["main"]!["branch"]);
        Assert.Equal(2UL, t["dev"]!["workshopId"]!.GetValue<ulong>());
        Assert.Null(t["dev"]!["title"]); // an existing item keeps its title
        Assert.Contains(plan.Notes, n => n.Contains("also found item 3"));
        Assert.Contains(plan.Notes, n => n.Contains("Mods/My Mod, your published items"));
    }

    [Fact]
    public void Build_without_items_creates_new_ones()
    {
        Write("Cool-Mod/Data/x.sbc", "");
        var plan = Init.Build(Path.Combine(root, "Cool-Mod"), ".", new InitOptions(null, Dev: true, Force: false), steamUser: null, [], []);
        var t = plan.Json["targets"]!;
        Assert.Null(t["main"]!["workshopId"]);
        Assert.Equal("Cool-Mod", (string?)t["main"]!["title"]);
        Assert.Equal("Private", (string?)t["main"]!["visibility"]);
        Assert.Equal("Cool-Mod (Dev)", (string?)t["dev"]!["title"]);
        Assert.Equal("Unlisted", (string?)t["dev"]!["visibility"]);
        Assert.Contains(plan.Notes, n => n.Contains("NO existing item"));

        // The result is a config semod reads back.
        var path = Path.Combine(root, "deploy.json");
        File.WriteAllText(path, plan.Json.ToJsonString());
        var config = RepoConfig.Load(root);
        Assert.True(config.Get("main").IsNew);
        Assert.Equal(["dev"], config.Get("dev").Branches);
    }

    [Fact]
    public void Build_names_a_lone_dev_item_dev_and_derives_the_main_title()
    {
        var item = new WorkshopItem(9, "Rocket Pack (Dev)", 22, 244850, Visibility.Unlisted, ["mod"], "", DateTimeOffset.UnixEpoch, 0, false);
        var plan = Init.Build(root, ".", new InitOptions(null, false, false), 22, [new(9, 22, "the repo's modinfo.sbmi", null, item)], ["main"]);
        var t = plan.Json["targets"]!;
        Assert.Equal(9UL, t["dev"]!["workshopId"]!.GetValue<ulong>());
        Assert.Equal("Rocket Pack", (string?)t["main"]!["title"]);
    }

    static string Sbmi(ulong id) =>
        $"<MyObjectBuilder_ModInfo><SteamIDOwner>1</SteamIDOwner><WorkshopIds><WorkshopId><Id>{id}</Id><ServiceName>Steam</ServiceName></WorkshopId></WorkshopIds></MyObjectBuilder_ModInfo>";

    void Write(string rel, string text)
    {
        var path = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
