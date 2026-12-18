using SeModPublisher;

namespace SeModPublisher.Tests;

public class ModContentTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("semod-test-").FullName;
    public void Dispose() => Directory.Delete(root, recursive: true);

    [Theory]
    [InlineData("modinfo.sbmi", "never uploaded by the game")]
    [InlineData("Data/height.bin", "blocked extension")]
    [InlineData("Data/Plugin.DLL", "blocked extension")]
    [InlineData("tools/build.ps1", "blocked extension")]
    [InlineData(".git/config", ".git folder")]
    [InlineData("Data/.vs/x.txt", ".vs folder")]
    [InlineData("Data/Scripts/Mod/Main.cs", null)]
    [InlineData("Data/Blocks.sbc", null)]
    [InlineData("Data/Scripts/modinfo.sbmi.txt", null)]
    [InlineData("Models/thing.mwm", null)]
    public void DropReason_follows_the_game(string path, string? expected) =>
        Assert.Equal(expected, ModContent.DropReason(path));

    [Fact]
    public void Metadata_matches_what_the_game_stores_on_the_item()
    {
        // As returned by Steam for items published by the game (checked live on 2026-12-17).
        const string live = "<?xml version=\"1.0\" encoding=\"utf-16\"?>\r\n<ModMetadata xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">\r\n  <ModVersion>1.0</ModVersion>\r\n</ModMetadata>";
        Assert.Equal(live, ModContent.SerializeMetadata("1.0"));
    }

    [Fact]
    public void Metadata_escapes_the_version() =>
        Assert.Contains("<ModVersion>1.0&lt;b&gt;</ModVersion>", ModContent.SerializeMetadata("1.0<b>"));

    [Fact]
    public void Tags_add_mod_and_NoScripts_like_the_game()
    {
        Assert.Equal(["Other", "mod"], ModContent.BuildTags(["Other"], hasScripts: true));
        Assert.Equal(["Other", "mod", "NoScripts"], ModContent.BuildTags(["Other", "Mod"], hasScripts: false));
        Assert.Equal(["mod"], ModContent.BuildTags(["NoScripts", " "], hasScripts: true));
    }

    [Fact]
    public void Stage_copies_content_drops_ignored_files_and_adds_metadata()
    {
        var src = Path.Combine(root, "Mod");
        Write(src, "Data/Scripts/A/Main.cs", "class A {}");
        Write(src, "Data/height.bin", "x");
        Write(src, "Data/height.txt", "x");
        Write(src, "modinfo.sbmi", "<x/>");
        Write(src, ".git/HEAD", "ref");
        Write(src, "thumb.jpg", "jpg");
        File.SetAttributes(Path.Combine(src, "Data/height.txt"), FileAttributes.ReadOnly);

        var stage = Path.Combine(root, "stage");
        var r = ModContent.Stage(src, stage, "1.0");

        Assert.Equal(["Data/Scripts/A/Main.cs", "Data/height.txt", "thumb.jpg", "metadata.mod"], r.Files);
        Assert.Equal([".git/HEAD", "Data/height.bin", "modinfo.sbmi"], r.Dropped.Select(d => d.File).Order(StringComparer.Ordinal));
        Assert.True(r.HasScripts);
        Assert.Equal(ModContent.SerializeMetadata("1.0"), File.ReadAllText(Path.Combine(stage, "metadata.mod")));
        Assert.False(File.GetAttributes(Path.Combine(stage, "Data/height.txt")).HasFlag(FileAttributes.ReadOnly));

        // Restaging replaces the old copy.
        File.Delete(Path.Combine(src, "thumb.jpg"));
        Assert.DoesNotContain("thumb.jpg", ModContent.Stage(src, stage, "1.0").Files);
        Assert.False(File.Exists(Path.Combine(stage, "thumb.jpg")));
    }

    [Fact]
    public void ModVersion_comes_from_metadata_mod_or_defaults()
    {
        var src = Path.Combine(root, "Mod");
        Directory.CreateDirectory(src);
        Assert.Equal("1.0", ModContent.ReadModVersion(src));
        Write(src, "metadata.mod", "<?xml version=\"1.0\" encoding=\"utf-8\"?><ModMetadata><ModVersion> 2.3 </ModVersion></ModMetadata>");
        Assert.Equal("2.3", ModContent.ReadModVersion(src));
    }

    [Fact]
    public void Preview_prefers_png_like_the_game()
    {
        var src = Path.Combine(root, "Mod");
        Write(src, "thumb.jpg", "j");
        Assert.EndsWith("thumb.jpg", ModContent.FindPreview(src));
        Write(src, "thumb.png", "p");
        Assert.EndsWith("thumb.png", ModContent.FindPreview(src));
    }

    static void Write(string dir, string rel, string text)
    {
        var path = Path.Combine(dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
