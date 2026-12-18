using SeModPublisher;

namespace SeModPublisher.Tests;

public class ScriptCheckTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("semod-test-").FullName;
    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void Version_is_decoded_like_MyVersion()
    {
        var g = new GameInstall("/x", 1211019);
        Assert.Equal((1, 211, 19), (g.Major, g.Minor, g.Build));
        Assert.Equal("1.211.019", g.Label);
    }

    [Fact]
    public void Whitelist_parse_skips_blank_lines_and_comments()
    {
        var w = Whitelist.Parse(["System.Text.*, mscorlib", "", "  # note", " System.Linq.*, System.Core "], "test");
        Assert.Equal(2, w.Count);
        Assert.True(w.Contains("System.Linq.*, System.Core"));
    }

    // The rest needs the game: it compiles against Bin64. Skipped (passes) where Space Engineers is not installed.
    static ScriptCheck? Checker() =>
        GameInstall.Find() is { } game ? new ScriptCheck(game, Whitelist.Load()) : null;

    [Fact]
    public void Reads_the_installed_game_version()
    {
        if (GameInstall.Find() is not { } game) return;
        Assert.Equal(1, game.Major);
        Assert.True(game.Minor >= 200);
    }

    [Fact]
    public void Allowed_mod_code_compiles()
    {
        if (Checker() is not { } check) return;
        Write("Data/Scripts/Good/Ok.cs", """
            using System.Collections.Generic;
            using System.Linq;
            using System.Text;
            using Sandbox.ModAPI;
            using VRage.Game.Components;
            using VRageMath;
            [MySessionComponentDescriptor(MyUpdateOrder.NoUpdate)]
            public class Ok : MySessionComponentBase
            {
                public override void LoadData()
                {
                    var sum = new List<int> { 1, 2 }.Where(x => x > 1).Sum();
                    var v = Vector3D.Normalize(new Vector3D(1, 2, 3));
                    MyAPIGateway.Utilities.ShowMessage("ok", new StringBuilder().Append(sum) + " " + v);
                }
                ~Ok() { }
            }
            """);
        var r = check.Check(root);
        Assert.True(r.Ok, string.Join("\n", r.Assemblies.SelectMany(a => a.Messages).Select(m => m.Text)));
    }

    [Fact]
    public void Prohibited_api_newer_csharp_and_pragma_fail()
    {
        if (Checker() is not { } check) return;
        Write("Data/Scripts/Bad/Bad.cs", """
            using System.IO;
            public class Bad
            {
            #pragma warning disable 168
                public string Read() { return File.ReadAllText("x"); }
                public void Seven() { int.TryParse("1", out var n); }
            }
            """);
        var r = check.Check(root);
        var text = string.Join("\n", r.Assemblies.Single().Messages.Select(m => m.Text));
        Assert.False(r.Ok);
        Assert.Contains("'File' is prohibited", text);
        Assert.Contains("File.ReadAllText(string path)' is prohibited", text);
        Assert.Contains("'#pragma warning' is prohibited", text);
        Assert.Contains("not available in C# 6", text);
    }

    [Fact]
    public void Blacklisted_attribute_and_loose_scripts_fail()
    {
        if (Checker() is not { } check) return;
        Write("Data/Scripts/Loose.cs", "class Loose {}");
        Write("Data/Scripts/S/S.cs", "[System.Diagnostics.CodeAnalysis.SuppressMessage(\"a\", \"b\")] class S {}");
        var r = check.Check(root);
        Assert.Contains(r.Problems, p => p.Contains("directly in Data/Scripts"));
        Assert.Contains(r.Assemblies.Single().Messages, m => m.IsError && m.Text.Contains("Blacklisted attribute"));
    }

    [Fact]
    public void Each_scripts_folder_is_its_own_assembly()
    {
        if (Checker() is not { } check) return;
        Write("Data/Scripts/A/A.cs", "public class A { }");
        Write("Data/Scripts/B/B.cs", "public class B { A a; }"); // A is in another assembly: does not resolve
        Write("Other/NotCompiled.cs", "this is not C#");
        var r = check.Check(root);
        Assert.True(r.Assemblies.Single(a => a.Folder == "A").Ok);
        Assert.False(r.Assemblies.Single(a => a.Folder == "B").Ok);
        Assert.Contains(r.Notes, n => n.Contains("outside Data/Scripts"));
    }

    void Write(string rel, string text)
    {
        var path = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
