using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using USceneGraph.Analyzers;

namespace USceneGraph.Specs;

public sealed class ProductAnalyzerTests
{
    private sealed class Snapshot(string data) : AdditionalText
    {
        public override string Path => "Assets/Code/" + SceneGraphAnalyzer.Filename;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(data);
    }

    private const string Prefix = "version 1\nscene A\nscene B\nasset A 2 Assets/Test/East.unity\n";
    private const string Contract = """
        namespace USceneGraph
        {
            public sealed class SceneLifecycleAttribute : System.Attribute { }
            public sealed class SceneScope
            {
                public int AcquireAsync() => 1;
                public int RunAsync() => 1;
                public int HoldAsync() => 1;
            }
            public interface ISceneInstance { void Activate(SceneScope api); }
            public abstract class SceneController
            {
                [SceneLifecycle] public abstract void Setup(SceneScope api);
                public abstract void Input(SceneScope api);
            }
        }
        namespace USceneGraph.Multiplayer
        {
            public sealed class SceneTimeline
            {
                public void Set() { }
                public void ConfirmThroughAsync() { }
                public void DisposeAsync() { }
            }
            public sealed class SceneConnections<T, P> { public void LeaveAsync() { } }
            public sealed class SceneSession<P> { public void DisposeAsync() { } }
            public sealed class EosLobbyScenes<P> { public void DisposeAsync() { } }
        }
        namespace UnityEngine.AddressableAssets
        {
            public static class Addressables
            {
                public static object LoadSceneAsync(object key) => key;
            }
        }
        namespace UnityEngine.SceneManagement
        {
            public static class SceneManager
            {
                public static void LoadSceneAsync(string path) { }
                public static void UnloadSceneAsync(int index) { }
            }
        }
        """;
    private static async Task<ImmutableArray<Diagnostic>> Run(string code, string data = Prefix, string? unityPath = null)
    {
        var options = unityPath == null ? CSharpParseOptions.Default :
            CSharpParseOptions.Default.WithPreprocessorSymbols("UNITY_5_3_OR_NEWER");
        var compilation = CSharpCompilation.Create("Game",
            [CSharpSyntaxTree.ParseText(Contract, options), CSharpSyntaxTree.ParseText(code, options, path: unityPath ?? "Game.cs")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error), Is.Empty);
        var result = await compilation.WithAnalyzers([new SceneGraphAnalyzer()],
            new AnalyzerOptions([new Snapshot(data)])).GetAnalyzerDiagnosticsAsync();
        Assert.That(result.Select(d => d.Id), Does.Not.Contain("AD0001"));
        return result;
    }

    [Test]
    public async Task AddressableGuidAndAddressAreCheckedWithoutTreatingThemAsBuildIndices()
    {
        const string row = "addressable B 12345678123456781234567812345678 Assets/Test/West.unity world%20west\n";
        var result = await Run("""
            using A = UnityEngine.AddressableAssets.Addressables;
            using UnityEngine.SceneManagement;
            class Driver {
                const string Target = "world west";
                void Load(string dynamic) {
                    A.LoadSceneAsync(Target);
                    A.LoadSceneAsync("12345678123456781234567812345678");
                    A.LoadSceneAsync("other");
                    A.LoadSceneAsync(dynamic);
                    SceneManager.LoadSceneAsync("West");
                    SceneManager.UnloadSceneAsync(0);
                }
            }
            """, Prefix + row, "Assets/Game.cs");
        Assert.That(result.Select(x => x.Id), Is.EquivalentTo(new[] { "USG005", "USG005", "USG005" }));
        var broken = await Run("", Prefix + row.Replace("12345678123456781234567812345678", "bad"));
        Assert.That(broken.Select(x => x.Id), Is.EqualTo(new[] { "USG009" }));
        var duplicate = await Run("", Prefix + row + "scene C\n" + row.Replace(" B ", " C ").Replace("West", "North"));
        Assert.That(duplicate.Select(x => x.Id), Does.Contain("USG009"));
    }

    [Test]
    public async Task ImplementsAndOverridesAreHooksButIndependentInputIsNot()
    {
        var result = await Run("""
            using USceneGraph;
            class Controller : SceneController, ISceneInstance {
                public override void Setup(SceneScope api) { var x = api.AcquireAsync(); }
                public override void Input(SceneScope api) { var x = api.AcquireAsync(); }
                void ISceneInstance.Activate(SceneScope api) { _ = api.AcquireAsync(); }
                void Abandoned(SceneScope api) { api.AcquireAsync(); }
                void Unclaimed(SceneScope api) { _ = api.RunAsync(); api.HoldAsync(); }
                [SceneLifecycle] void Forbidden(SceneScope api) { var a = api.RunAsync(); var b = api.HoldAsync(); }
                int RunAsync() => 1;
                void Unrelated() { RunAsync(); }
            }
            """);
        Assert.That(result.Count(d => d.Id == "USG004"), Is.EqualTo(4));
        Assert.That(result.Where(d => d.Id == "USG006").Select(d => d.Severity),
            Is.EqualTo(Enumerable.Repeat(DiagnosticSeverity.Warning, 3)));
        Assert.That(result.Length, Is.EqualTo(7));
    }

    [Test]
    public async Task OnlyRealMultiplayerWaitsAreRejectedInLifecycleMethods()
    {
        var result = await Run("""
            using USceneGraph;
            using USceneGraph.Multiplayer;
            class Controller {
                [SceneLifecycle] void Setup(SceneTimeline t, SceneConnections<int, string> links,
                    SceneSession<string> session, EosLobbyScenes<string> lobby) {
                    t.Set();
                    t.ConfirmThroughAsync();
                    t.DisposeAsync();
                    links.LeaveAsync();
                    session.DisposeAsync();
                    lobby.DisposeAsync();
                    ConfirmThroughAsync();
                    DisposeAsync();
                }
                void OnTick(SceneTimeline t) => t.ConfirmThroughAsync();
                void ConfirmThroughAsync() { }
                void DisposeAsync() { }
            }
            """);
        Assert.That(result.Select(d => d.Id), Is.EqualTo(Enumerable.Repeat("USG004", 5)));
    }

    [Test]
    public async Task UnityPackageSceneNumbersDoNotBelongToTheGame()
    {
        const string call = "class Code { void Test() => UnityEngine.SceneManagement.SceneManager.UnloadSceneAsync(2); }";
        Assert.That(await Run(call, unityPath: "Library/PackageCache/example/Script.cs"), Is.Empty);
        Assert.That((await Run(call, unityPath: "Assets/Script.cs")).Single().Id, Is.EqualTo("USG005"));
    }

    [Test]
    public async Task OnlyKnownSceneManagerArgumentsAreDiagnosed()
    {
        var result = await Run("""
            using SM = UnityEngine.SceneManagement.SceneManager;
            class Calls {
                void Enter(string dynamicTarget) {
                    SM.LoadSceneAsync("Assets/Test/East.unity");
                    SM.LoadSceneAsync("east");
                    SM.LoadSceneAsync("Home");
                    SM.LoadSceneAsync(dynamicTarget);
                    SM.UnloadSceneAsync(2);
                    SM.UnloadSceneAsync(5);
                }
            }
            """);
        Assert.That(result.Select(d => d.Id), Is.EquivalentTo(new[] { "USG005", "USG005", "USG005" }));
    }

    [Test]
    public async Task ServiceNeedsADirectOwnerAndObservationNeverCreatesOne()
    {
        var first = await Run("", Prefix + "observe A B\nservice A B");
        Assert.That(first.Single().Id, Is.EqualTo("USG007"));
        Assert.That(await Run("", Prefix + "service A B\nrequires A B\nroute B A"), Is.Empty);
    }

    [Test]
    public async Task DeepGraphsAndTwoIndependentCyclesHaveDeterministicLocations()
    {
        var text = new System.Text.StringBuilder(Prefix);
        for (int i = 0; i < 10000; i++)
        {
            text.AppendLine("scene S" + i);
            if (i != 0) text.AppendLine($"requires S{i - 1} S{i}");
        }
        var result = await Run("", text + "requires S9999 S9988\nrequires A B\nrequires B A");
        Assert.That(result.Length, Is.EqualTo(2));
        Assert.That(result.Select(d => d.AdditionalLocations.Count), Is.EquivalentTo(new[] { 11, 1 }));
    }
}
