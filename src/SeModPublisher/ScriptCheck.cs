using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SeModPublisher;

internal sealed record ScriptMessage(bool IsError, string Text);

internal sealed record ScriptAssembly(string Folder, IReadOnlyList<string> Files, IReadOnlyList<ScriptMessage> Messages)
{
    public bool Ok => !Messages.Any(m => m.IsError);
}

internal sealed record ScriptCheckResult(IReadOnlyList<ScriptAssembly> Assemblies, IReadOnlyList<string> Problems, IReadOnlyList<string> Notes)
{
    public bool Ok => Problems.Count == 0 && Assemblies.All(a => a.Ok);
    public int Errors => Problems.Count + Assemblies.Sum(a => a.Messages.Count(m => m.IsError));
}

/// <summary>
/// Compiles a mod's scripts the way the game does when a world loads (MyScriptManager.LoadScripts,
/// MyScriptCompiler.Compile with MyApiTarget.Mod, decompiled client 1.211.019): one assembly per folder under
/// Data/Scripts, C# 6, Release, x64, no unsafe code, the game's references and symbols, the Mod API whitelist
/// (WhitelistDiagnosticAnalyzer) and the attribute blacklist (MyBlacklistSyntaxVisitor).
/// Not reproduced: the game's ProtoMember / perf counter rewriting, which does not change what compiles.
/// </summary>
internal sealed class ScriptCheck
{
    // MySpaceGameDefaultIlCompiler.InitIlCompiler + the MyScriptCompiler constructor
    static readonly string[] GameReferences =
    [
        "Sandbox.Game.dll", "Sandbox.Common.dll", "Sandbox.Graphics.dll", "VRage.dll", "VRage.Library.dll",
        "VRage.Math.dll", "VRage.Game.dll", "VRage.Render.dll", "VRage.Input.dll", "SpaceEngineers.ObjectBuilders.dll",
        "SpaceEngineers.Game.dll", "System.Collections.Immutable.dll", "ProtoBuf.Net.Core.dll", "VRage.Scripting.dll",
    ];
    // The game runs on .NET Framework 4.8: typeof(int), HashSet<>, Uri, XmlEntity, plus the facades it adds.
    static readonly string[] FrameworkReferences =
        ["mscorlib.dll", "System.dll", "System.Core.dll", "System.Xml.dll", "netstandard.dll", "System.Runtime.dll", "System.Collections.dll"];

    readonly GameInstall game;
    readonly Whitelist whitelist;
    readonly ImmutableArray<MetadataReference> references;

    public ScriptCheck(GameInstall game, Whitelist whitelist)
    {
        this.game = game;
        this.whitelist = whitelist;
        var refsDir = Path.Combine(AppContext.BaseDirectory, "refs", "net48");
        var list = new List<MetadataReference>();
        foreach (var f in GameReferences)
        {
            var path = Path.Combine(game.Bin64, f);
            if (!File.Exists(path)) throw new UserException($"game file missing: {path}");
            list.Add(MetadataReference.CreateFromFile(path));
        }
        foreach (var f in FrameworkReferences)
        {
            var path = Path.Combine(refsDir, f);
            if (!File.Exists(path)) throw new UserException($"reference assembly missing next to the tool: {path}");
            list.Add(MetadataReference.CreateFromFile(path));
        }
        references = [.. list];
    }

    /// <summary>MySpaceGameDefaultIlCompiler: branch (public branch = STABLE), STABLE, VERSION_minor, BUILD_build.</summary>
    public IReadOnlyList<string> Symbols => ["BRANCH_STABLE", "STABLE", $"VERSION_{game.Minor}", $"BUILD_{game.Build}"];

    public ScriptCheckResult Check(string modFolder)
    {
        var problems = new List<string>();
        var notes = new List<string>();
        var scriptsDir = Path.Combine(modFolder, "Data", "Scripts");
        var allCs = Directory.EnumerateFiles(modFolder, "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(modFolder, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();
        var outside = allCs.Where(f => !f.StartsWith("Data/Scripts/", StringComparison.OrdinalIgnoreCase)).ToList();
        if (outside.Count > 0)
            notes.Add($"{outside.Count} .cs file(s) outside Data/Scripts are not compiled by the game: {string.Join(", ", outside.Take(3))}{(outside.Count > 3 ? ", …" : "")}");

        var inScripts = allCs.Except(outside).ToList();
        var loose = inScripts.Where(f => f.Count(c => c == '/') == 2).ToList();
        if (loose.Count > 0)
            problems.Add($"script(s) directly in Data/Scripts: {string.Join(", ", loose)}. The game wants them in a subfolder (Data/Scripts/<Name>/), and may skip all of the mod's scripts otherwise");

        var assemblies = new List<ScriptAssembly>();
        foreach (var group in inScripts.Except(loose).GroupBy(f => f.Split('/')[2], StringComparer.Ordinal))
            assemblies.Add(Compile(modFolder, group.Key, group.ToList()));
        return new ScriptCheckResult(assemblies, problems, notes);
    }

    ScriptAssembly Compile(string modFolder, string folder, List<string> files)
    {
        var parse = new CSharpParseOptions(LanguageVersion.CSharp6, DocumentationMode.None).WithPreprocessorSymbols(Symbols);
        var trees = files.Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(modFolder, f)), parse, f, Encoding.UTF8)).ToList();
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: OptimizationLevel.Release, checkOverflow: false, allowUnsafe: false, platform: Platform.X64);
        var compilation = CSharpCompilation.Create($"Check_{folder}", trees, references, options);

        var messages = new List<ScriptMessage>();

        // MyBlacklistSyntaxVisitor: blacklisted attributes fail the mod before anything else.
        foreach (var tree in trees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var attr in tree.GetRoot().DescendantNodes().OfType<AttributeSyntax>())
            {
                var type = model.GetTypeInfo(attr).Type ?? model.GetSymbolInfo(attr).Symbol?.ContainingType;
                var name = type?.ToDisplayString(BlacklistNameFormat);
                if (name == "System.Diagnostics.CodeAnalysis.SuppressMessageAttribute")
                    messages.Add(new ScriptMessage(true, $"{Where(attr.GetLocation())}: Error: Blacklisted attribute {name} was used."));
            }
        }
        if (messages.Count > 0) return new ScriptAssembly(folder, files, messages);

        // Compiler errors plus the whitelist analyzer, reported like MyScriptCompiler.AnalyzeDiagnostics.
        var analyzer = new WhitelistAnalyzer(whitelist);
        var diagnostics = compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(analyzer))
            .GetAllDiagnosticsAsync().GetAwaiter().GetResult();
        var success = !diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
        foreach (var d in diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning).OrderByDescending(d => d.Severity))
        {
            if (d.Severity == DiagnosticSeverity.Warning && !success) continue;
            messages.Add(new ScriptMessage(d.Severity == DiagnosticSeverity.Error, $"{Where(d.Location)}: {d.Severity}: {d.GetMessage()}"));
        }
        return new ScriptAssembly(folder, files, messages);
    }

    static readonly SymbolDisplayFormat BlacklistNameFormat =
        new(SymbolDisplayGlobalNamespaceStyle.Omitted, SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces);

    static string Where(Location l)
    {
        var span = l.GetMappedLineSpan();
        return $"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1})";
    }
}

/// <summary>The Mod API whitelist keys (MyScriptWhitelist.GetWhitelist() for the ModApi target).</summary>
internal sealed class Whitelist(IReadOnlySet<string> keys, string source)
{
    public string Source => source;
    public int Count => keys.Count;
    public bool Contains(string key) => keys.Contains(key);

    public static Whitelist Load()
    {
        var path = Environment.GetEnvironmentVariable("SEMOD_WHITELIST") is { Length: > 0 } env ? env
            : Path.Combine(AppContext.BaseDirectory, "refs", "ModApiWhitelist.txt");
        if (!File.Exists(path)) throw new UserException($"Mod API whitelist not found: {path}");
        return Parse(File.ReadLines(path), path);
    }

    public static Whitelist Parse(IEnumerable<string> lines, string source) =>
        new(lines.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToHashSet(StringComparer.Ordinal), source);
}

/// <summary>
/// The game's WhitelistDiagnosticAnalyzer and MyScriptWhitelist.IsWhitelisted / TypeKeyExtensions, for the
/// ModApi target (no in-game blacklist, finalizers allowed).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class WhitelistAnalyzer(Whitelist whitelist) : DiagnosticAnalyzer
{
    internal static readonly DiagnosticDescriptor ProhibitedMember = new("ProhibitedMemberRule", "Prohibited Type Or Member",
        "The type or member '{0}' is prohibited", "Whitelist", DiagnosticSeverity.Error, true);
    internal static readonly DiagnosticDescriptor ProhibitedLanguageElement = new("ProhibitedLanguageElement", "Prohibited Language Element",
        "The language element '{0}' is prohibited", "Whitelist", DiagnosticSeverity.Error, true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(ProhibitedMember, ProhibitedLanguageElement);

    public override void Initialize(AnalysisContext context) =>
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.PragmaWarningDirectiveTrivia, SyntaxKind.DestructorDeclaration,
            SyntaxKind.AliasQualifiedName, SyntaxKind.QualifiedName, SyntaxKind.GenericName, SyntaxKind.IdentifierName);

    void Analyze(SyntaxNodeAnalysisContext context)
    {
        var node = context.Node;
        if (node.IsKind(SyntaxKind.PragmaWarningDirectiveTrivia))
        {
            context.ReportDiagnostic(Diagnostic.Create(ProhibitedLanguageElement, node.GetLocation(), "#pragma warning"));
            return;
        }
        if (node.IsKind(SyntaxKind.DestructorDeclaration)) return; // only prohibited for in-game scripts
        if (node.Parent is { } p && (p.IsKind(SyntaxKind.QualifiedName) || p.IsKind(SyntaxKind.AliasQualifiedName))) return;

        var symbol = context.SemanticModel.GetSymbolInfo(node).Symbol;
        if (symbol != null && !IsInSource(symbol) && !IsWhitelisted(symbol))
            context.ReportDiagnostic(Diagnostic.Create(ProhibitedMember, node.GetLocation(), symbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
    }

    internal bool IsWhitelisted(ISymbol symbol)
    {
        if (symbol is INamedTypeSymbol type) return TypeQuantity(type) != Quantity.None;
        if (IsMember(symbol)) return IsMemberWhitelisted(symbol);
        return true;
    }

    enum Quantity { None, ThisOnly, AllMembers }

    Quantity TypeQuantity(INamedTypeSymbol type)
    {
        if (NamespaceAllowed(type.ContainingNamespace)) return Quantity.AllMembers;
        if (whitelist.Contains(TypeKey(type, all: true))) return Quantity.AllMembers;
        if (whitelist.Contains(TypeKey(type, all: false))) return Quantity.ThisOnly;
        return Quantity.None;
    }

    bool NamespaceAllowed(INamespaceSymbol? ns) =>
        ns != null && whitelist.Contains(Display(ns) + ".*, " + AssemblyName(ns));

    bool IsMemberWhitelisted(ISymbol? member)
    {
        while (member != null)
        {
            if (member.ContainingType != null && TypeQuantity(member.ContainingType) == Quantity.AllMembers) return true;
            if (whitelist.Contains(MemberKey(member))) return true;
            if (!member.IsOverride) break;
            member = Overridden(member);
        }
        return false;
    }

    static string TypeKey(ITypeSymbol type, bool all)
    {
        type = type switch
        {
            INamedTypeSymbol { IsGenericType: true } n when !n.IsDefinition => n.OriginalDefinition,
            IPointerTypeSymbol ptr => ptr.PointedAtType,
            _ => type,
        };
        return Display(type) + (all ? "+*, " : ", ") + AssemblyName(type);
    }

    static string MemberKey(ISymbol member)
    {
        if (member is IMethodSymbol { IsGenericMethod: true, IsDefinition: false } m)
        {
            var def = m.OriginalDefinition;
            if (def.IsExtensionMethod && def.ReducedFrom != null) def = def.ReducedFrom;
            return Display(def) + ", " + AssemblyName(member);
        }
        return Display(member) + ", " + AssemblyName(member);
    }

    static string Display(ISymbol s) => s.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
    static string AssemblyName(ISymbol s) => s.ContainingAssembly?.Name ?? "";
    static bool IsMember(ISymbol s) => s is IEventSymbol or IFieldSymbol or IPropertySymbol or IMethodSymbol;
    static bool IsInSource(ISymbol s) => s.Locations.All(l => l.IsInSource);

    static ISymbol? Overridden(ISymbol s) => s switch
    {
        IMethodSymbol m => m.OverriddenMethod,
        IPropertySymbol p => p.OverriddenProperty,
        IEventSymbol e => e.OverriddenEvent,
        ITypeSymbol t => t.BaseType,
        _ => null,
    };
}

internal static class ScriptReport
{
    /// <summary>Runs the check and prints it; null when the game is not installed (check skipped).</summary>
    public static ScriptCheckResult? Run(string modFolder, TextWriter output, bool showWarnings)
    {
        var game = GameInstall.Find();
        if (game == null)
        {
            output.WriteLine("Scripts  NOT CHECKED: Space Engineers not found in any Steam library (set SE_BIN64 to its Bin64)");
            return null;
        }
        var whitelist = Whitelist.Load();
        var check = new ScriptCheck(game, whitelist);
        var result = check.Check(modFolder);
        var files = result.Assemblies.Sum(a => a.Files.Count);
        output.WriteLine($"Scripts  {(files == 0 ? "none" : $"{files} file(s) in {result.Assemblies.Count} assembly(ies)")}, game {game.Label} ({string.Join(" ", check.Symbols)}), C# 6, {whitelist.Count} whitelist keys");
        foreach (var p in result.Problems) output.WriteLine($"         ✗ {p}");
        foreach (var n in result.Notes) output.WriteLine($"         note: {n}");
        foreach (var a in result.Assemblies)
        {
            var errors = a.Messages.Count(m => m.IsError);
            var warnings = a.Messages.Count - errors;
            output.WriteLine($"         {a.Folder}: {(errors > 0 ? $"{errors} error(s)" : "compiles")}{(warnings > 0 ? $", {warnings} warning(s)" : "")}");
            foreach (var m in a.Messages.Where(m => m.IsError || showWarnings).Take(50))
                output.WriteLine($"           {m.Text}");
            if (a.Messages.Count(m => m.IsError || showWarnings) > 50) output.WriteLine("           …");
        }
        return result;
    }
}
