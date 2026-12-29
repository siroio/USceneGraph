using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace USceneGraph.Specs;

[TestFixture(false)]
[TestFixture(true)]
public sealed class AnalyzerTests(bool product)
{
    private sealed class Input(string path, string content) : AdditionalText
    {
        public override string Path => path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
    }

    private const string CatalogFile = "Scenes.USceneGraph.additionalfile";
    private const string Valid = "version 1\nscene Town\nscene Terrain\nrequires Town Terrain\nobserve Terrain Town";
    private const string Api = """
        namespace USceneGraph
        {
            public sealed class SceneLifecycleAttribute : System.Attribute { }
            public sealed class SceneScope { public void AcquireAsync() { } }
        }
        """;

    private async Task<ImmutableArray<Diagnostic>> Run(string source, params AdditionalText[] inputs)
    {
        var compilation = CSharpCompilation.Create("Game",
            [CSharpSyntaxTree.ParseText(Api, path: "Contract.cs"), CSharpSyntaxTree.ParseText(source, path: "Game.cs")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error), Is.Empty);
        var options = new AnalyzerOptions(inputs.ToImmutableArray());
        DiagnosticAnalyzer analyzer = product ? new Analyzers.SceneGraphAnalyzer() : new ReviewAnalyzer();
        var diagnostics = await compilation.WithAnalyzers([analyzer], options).GetAnalyzerDiagnosticsAsync();
        Assert.That(diagnostics.Select(d => d.Id), Does.Not.Contain("AD0001"));
        return diagnostics;
    }

    [Test]
    public async Task ValidateEditableCatalog()
    {
        var content = await File.ReadAllTextAsync(Path.Combine(TestContext.CurrentContext.TestDirectory, CatalogFile));
        var diagnostics = await Run("", new Input(CatalogFile, content));
        foreach (var problem in diagnostics.OrderBy(d => d.Location.SourceSpan.Start))
        {
            var lines = problem.AdditionalLocations.Prepend(problem.Location)
                .Select(l => l.GetLineSpan().StartLinePosition.Line + 1);
            TestContext.Out.WriteLine($"{problem.Id} {problem.GetMessage()}  {CatalogFile}  lines {string.Join(", ", lines)}");
        }
        Assert.That(diagnostics, Is.Empty, "Fix the listed catalog entries before loading.");
        TestContext.Out.WriteLine("Load order: " + string.Join(" -> ", Catalog.Parse(content).DependencyFirst()));
    }

    [TestCase("requires Town Town", "USG002")]
    [TestCase("requires Town Missing", "USG003")]
    [TestCase("scene Town", "USG009")]
    public async Task InvalidEdgeOrKeyPointsAtTheDefinition(string input, string code)
    {
        var d = (await Run("", new Input(CatalogFile, Valid + "\n" + input))).Single();
        Assert.AreEqual(code, d.Id);
        Assert.AreEqual(6, d.Location.GetLineSpan().StartLinePosition.Line + 1);
    }

    [Test]
    public async Task CrossAssemblySnapshotReportsActualCycleAndAllSourceEdges()
    {
        var result = await Run("", new Input(CatalogFile, Valid + "\nrequires Terrain Town"),
            new Input("Noise.Unrelated.additionalfile", "ignored"));
        var d = result.Single();
        Assert.AreEqual("USG001", d.Id);
        Assert.AreEqual(DiagnosticSeverity.Error, d.Severity);
        Assert.That(d.GetMessage(), Does.Contain("Terrain -> Town -> Terrain"));
        var places = d.AdditionalLocations.Prepend(d.Location).Select(l => l.GetLineSpan()).ToList();
        Assert.That(places.Select(p => p.Path), Is.All.EqualTo(CatalogFile));
        Assert.That(places.Select(p => p.StartLinePosition.Line + 1), Is.EqualTo(new[] { 6, 4 }));
    }

    [Test]
    public async Task MissingSnapshotDoesNotClaimSuccess()
    {
        var diagnostics = await Run("");
        Assert.That(diagnostics.Select(d => d.Id), Is.EquivalentTo(new[] { "USG009" }));
    }

    [Test]
    public async Task DuplicateSnapshotCannotSilentlyShadowAnother()
    {
        var diagnostics = await Run("", new Input(CatalogFile, Valid), new Input("Other/" + CatalogFile, Valid));
        Assert.That(diagnostics.Select(d => d.Id), Is.EquivalentTo(new[] { "USG009" }));
    }

    [Test]
    public async Task UsesSymbolsForForbiddenAcquireAndIgnoresLookalikes()
    {
        const string program = """
            using Alias = USceneGraph.SceneScope;
            class Other { public void AcquireAsync() { } }
            class Entry {
                [USceneGraph.SceneLifecycle]
                void Begin(Alias scope, Other lookalike) {
                    lookalike.AcquireAsync();
                    scope.AcquireAsync();
                }
                void Later(Alias scope) { scope.AcquireAsync(); }
            }
            """;
        var d = (await Run(program, new Input(CatalogFile, Valid))).Single();
        Assert.AreEqual("USG004", d.Id);
        Assert.AreEqual("Game.cs", d.Location.GetLineSpan().Path);
        Assert.AreEqual(7, d.Location.GetLineSpan().StartLinePosition.Line + 1);
    }
}
