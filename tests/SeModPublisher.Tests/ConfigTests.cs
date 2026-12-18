using SeModPublisher;

namespace SeModPublisher.Tests;

public class ConfigTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("semod-test-").FullName;
    public void Dispose() => Directory.Delete(root, recursive: true);

    // A typical deploy.json: a public main item and an unlisted dev twin.
    const string Typical = """
        {
          "targets": {
            "main": {
              "folder": "My Mod",
              "workshopId": 1000000001,
              "steamIdOwner": "76561190000000001",
              "branch": "main"
            },
            "dev": {
              "folder": "My Mod (Dev)",
              "workshopId": 1000000002,
              "steamIdOwner": "76561190000000002",
              "branch": "dev",
              "visibility": "Unlisted"
            }
          }
        }
        """;

    [Fact]
    public void Reads_existing_deploy_json()
    {
        var c = RepoConfig.Parse(root, "deploy.json", Typical);
        var dev = c.Get("DEV");
        Assert.Equal(1000000002UL, dev.WorkshopId);
        Assert.Equal(76561190000000002UL, dev.SteamIdOwner);
        Assert.Equal(["dev"], dev.Branches);
        Assert.Equal(Visibility.Unlisted, dev.Visibility);
        Assert.Equal("Mod", dev.Source);
        Assert.Empty(dev.Tags);
        Assert.Null(c.Get("main").Visibility);
        Assert.False(dev.IsNew);
    }

    [Fact]
    public void Missing_workshopId_means_a_new_item()
    {
        var c = RepoConfig.Parse(root, "deploy.json", """{ "source": "Content", "targets": { "x": { "workshopId": "", "title": "X", "tags": ["Other"] } } }""");
        var x = c.Get("x");
        Assert.True(x.IsNew);
        Assert.Equal("Content", x.Source);
        Assert.Equal(["Other"], x.Tags);
    }

    [Theory]
    [InlineData("""{ "targets": {} }""", "no \"targets\"")]
    [InlineData("""{ "targets": { "a": { "workshopId": "abc" } } }""", "not a Steam ID")]
    [InlineData("""{ "targets": { "a": { "visibility": "hidden" } } }""", "unknown visibility")]
    [InlineData("""{ "targets": """, "deploy.json")]
    public void Bad_config_gives_a_clear_error(string json, string expected) =>
        Assert.Contains(expected, Assert.Throws<UserException>(() => RepoConfig.Parse(root, "deploy.json", json)).Message);

    [Fact]
    public void Unknown_target_lists_the_known_ones() =>
        Assert.Contains("main, dev", Assert.Throws<UserException>(() => RepoConfig.Parse(root, "deploy.json", Typical).Get("beta")).Message);

    [Fact]
    public void SaveWorkshopId_updates_only_that_target()
    {
        File.WriteAllText(Path.Combine(root, "deploy.json"), """{ "targets": { "new": { "title": "N", "folder": "keep me" }, "old": { "workshopId": 5 } } }""");
        var c = RepoConfig.Load(root);
        c.SaveWorkshopId("NEW", 123456789012UL);
        var again = RepoConfig.Load(root);
        Assert.Equal(123456789012UL, again.Get("new").WorkshopId);
        Assert.Equal(5UL, again.Get("old").WorkshopId);
        Assert.Contains("keep me", File.ReadAllText(Path.Combine(root, "deploy.json")));
    }
}
