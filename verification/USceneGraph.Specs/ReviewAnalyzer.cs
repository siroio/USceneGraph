using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace USceneGraph.Specs;

// Probe for the verification suite only. Unity import and asset generation are separate gates.
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class ReviewAnalyzer : DiagnosticAnalyzer
{
    private const string Filename = "Scenes.USceneGraph.additionalfile";
    private static readonly DiagnosticDescriptor ForbiddenAcquire = Rule("USG004", "ライフサイクル中のシーン取得は禁止です");
    private static readonly DiagnosticDescriptor InvalidInput = Rule("USG009", "カタログの形式または入力数が不正です");
    private static readonly ImmutableArray<DiagnosticDescriptor> Rules =
    [
        Rule("USG001", "必須依存が循環しています"),
        Rule("USG002", "シーン自身への必須依存です"),
        Rule("USG003", "未定義のシーンです"),
        ForbiddenAcquire,
        InvalidInput
    ];

    private static DiagnosticDescriptor Rule(string code, string title) =>
        new(code, title, title + " ({0})", "USceneGraph", DiagnosticSeverity.Error, true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => Rules;
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationAction(InspectSnapshot);
        context.RegisterCompilationStartAction(start =>
        {
            var scope = start.Compilation.GetTypeByMetadataName("USceneGraph.SceneScope");
            var hook = start.Compilation.GetTypeByMetadataName("USceneGraph.SceneLifecycleAttribute");
            if (scope == null || hook == null) return;
            start.RegisterOperationAction(op =>
            {
                var method = ((IInvocationOperation)op.Operation).TargetMethod;
                if (method.Name != "AcquireAsync" ||
                    !SymbolEqualityComparer.Default.Equals(method.ContainingType, scope)) return;
                if (op.ContainingSymbol.GetAttributes().Any(a =>
                    SymbolEqualityComparer.Default.Equals(a.AttributeClass, hook)))
                    op.ReportDiagnostic(Diagnostic.Create(ForbiddenAcquire, op.Operation.Syntax.GetLocation(), method.Name));
            }, OperationKind.Invocation);
        });
    }

    private static void InspectSnapshot(CompilationAnalysisContext context)
    {
        var files = context.Options.AdditionalFiles.Where(f => Path.GetFileName(f.Path) == Filename).ToArray();
        if (files.Length != 1 || files[0].GetText(context.CancellationToken) is not { } text)
        {
            context.ReportDiagnostic(Diagnostic.Create(InvalidInput, Location.None, Filename));
            return;
        }

        Location At(int number)
        {
            var span = text.Lines[number - 1].Span;
            return Location.Create(files[0].Path, span, text.Lines.GetLinePositionSpan(span));
        }
        foreach (var problem in Catalog.Parse(text.ToString()).Problems)
        {
            var rule = Rules.Single(r => r.Id == problem.Code);
            context.ReportDiagnostic(Diagnostic.Create(rule, At(problem.Lines[0]),
                problem.Lines.Skip(1).Select(At), properties: null, string.Join(" -> ", problem.Path)));
        }
    }
}
