using SeModPublisher;

namespace SeModPublisher.Tests;

public class BranchTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("semod-test-").FullName;
    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(root, recursive: true);
    }

    [Theory]
    [InlineData("dev", "dev", true)]
    [InlineData("dev", "dev2", false)]
    [InlineData("feature/*", "feature/hellions", true)]
    [InlineData("feature/*", "feature/a/b", true)]
    [InlineData("feature/*", "feature", false)]
    [InlineData("lava-*", "lava-visuals", true)]
    [InlineData("v?", "v2", true)]
    [InlineData("v?", "v10", false)]
    [InlineData("a.b", "aXb", false)]
    [InlineData("*", "anything/at/all", true)]
    public void Patterns_match_like_globs(string pattern, string branch, bool expected) =>
        Assert.Equal(expected, BranchPatterns.Matches(pattern, branch));

    [Fact]
    public void No_patterns_means_any_branch() => Assert.True(BranchPatterns.Matches([], "whatever"));

    [Fact]
    public void Config_takes_a_name_or_a_list()
    {
        var c = RepoConfig.Parse(root, "deploy.json", """
            { "targets": {
                "one": { "branch": "main" },
                "many": { "branch": ["dev", "feature/*"] },
                "alias": { "branches": ["x"] },
                "any": { } } }
            """);
        Assert.Equal(["main"], c.Get("one").Branches);
        Assert.Equal(["dev", "feature/*"], c.Get("many").Branches);
        Assert.Equal(["x"], c.Get("alias").Branches);
        Assert.Empty(c.Get("any").Branches);
        Assert.Equal("one of \"dev\", \"feature/*\"", BranchPatterns.Describe(c.Get("many").Branches));
    }

    [Theory]
    [InlineData("""{ "targets": { "a": { "branch": "" } } }""")]
    [InlineData("""{ "targets": { "a": { "branch": ["dev", 3] } } }""")]
    [InlineData("""{ "targets": { "a": { "branch": 5 } } }""")]
    public void Bad_branch_values_are_rejected(string json) =>
        Assert.Contains("branch", Assert.Throws<UserException>(() => RepoConfig.Parse(root, "deploy.json", json)).Message);

    [Fact]
    public void Pending_reads_every_matching_branch_without_switching()
    {
        var git = new Git(root);
        git.Run("init", "-q", "-b", "dev");
        git.Run("config", "user.name", "t");
        git.Run("config", "user.email", "t@t");
        git.Run("config", "commit.gpgsign", "false");
        git.Run("commit", "-q", "--allow-empty", "-m", "base");
        git.Run("tag", "dev/2026-01-01-0000");
        git.Run("commit", "-q", "--allow-empty", "-m", "on dev");
        git.Run("switch", "-q", "-c", "feature/a");
        git.Run("commit", "-q", "--allow-empty", "-m", "feature one");
        git.Run("commit", "-q", "--allow-empty", "-m", "feature two");
        git.Run("switch", "-q", "-c", "other");
        git.Run("switch", "-q", "dev");

        var target = new TargetConfig("dev", 1, 0, ["dev", "feature/*"], null, [], null, null, "Mod");
        var pending = Pending.For(git, target, since: null);

        Assert.Equal(["dev", "feature/a"], pending.Select(p => p.Branch));
        Assert.True(pending[0].Current);
        Assert.Equal(["on dev"], pending[0].Subjects);
        Assert.Equal(["feature two", "feature one", "on dev"], pending[1].Subjects);
        Assert.Equal("dev", git.Branch()); // nothing was checked out

        var none = new TargetConfig("rel", 1, 0, ["release/*"], null, [], null, null, "Mod");
        Assert.Empty(Pending.For(git, none, since: null));
    }
}

public class TargetForBranchTests
{
    static RepoConfig Config(string json) => RepoConfig.Parse("/repo", "deploy.json", json);

    const string Json = """
        { "targets": {
            "main": { "branch": "main" },
            "dev":  { "branch": ["dev", "feature/*"] },
            "lava": { "branch": "feature/lava" },
            "test": { "branch": "test-*" },
            "exp":  { "branch": "test-*" } } }
        """;

    [Theory]
    [InlineData("main", "main")]
    [InlineData("dev", "dev")]
    [InlineData("feature/hellions", "dev")]
    [InlineData("feature/lava", "lava")] // an exact name beats dev's pattern
    public void Picks_the_target_of_the_branch(string branch, string expected) =>
        Assert.Equal(expected, Config(Json).ForBranch(branch).Name);

    [Fact]
    public void No_match_lists_the_targets() =>
        Assert.Contains("main: main", Assert.Throws<UserException>(() => Config(Json).ForBranch("hotfix")).Message);

    [Fact]
    public void A_tie_asks_for_the_name() =>
        Assert.Contains("several targets (test, exp)", Assert.Throws<UserException>(() => Config(Json).ForBranch("test-1")).Message);

    [Fact]
    public void A_target_for_any_branch_is_the_fallback()
    {
        var c = Config("""{ "targets": { "only": { }, "dev": { "branch": "dev" } } }""");
        Assert.Equal("dev", c.ForBranch("dev").Name);
        Assert.Equal("only", c.ForBranch("whatever").Name);
    }
}
