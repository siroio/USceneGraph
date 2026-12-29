using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace USceneGraph.Analyzers
{
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class SceneGraphAnalyzer : DiagnosticAnalyzer
    {
        public const string Filename = "Scenes.USceneGraph.additionalfile";
        private static readonly DiagnosticDescriptor Hook = Rule("USG004", "ライフサイクル内で追加取得はできません");
        private static readonly DiagnosticDescriptor Direct = Rule("USG005", "管理シーンは SceneScope を通して操作してください");
        private static readonly DiagnosticDescriptor Discarded = Rule("USG006", "取得結果を破棄しています。所有者と返却時点を確認してください",
            DiagnosticSeverity.Warning);
        private static readonly DiagnosticDescriptor Invalid = Rule("USG009", "解析入力を確認してください");
        private static readonly ImmutableArray<DiagnosticDescriptor> Rules = ImmutableArray.Create(
            Rule("USG001", "必須依存が循環しています"), Rule("USG002", "自身への必須依存です"),
            Rule("USG003", "未登録のシーンです"), Hook, Direct, Discarded,
            Rule("USG007", "必須サービスを所有する依存がありません"), Invalid);

        private static DiagnosticDescriptor Rule(string code, string name, DiagnosticSeverity severity = DiagnosticSeverity.Error)
            => new(code, name, name + " ({0})", "USceneGraph", severity, true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => Rules;

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterCompilationStartAction(Start);
        }

        private static void Start(CompilationStartAnalysisContext context)
        {
            // Unity attaches a root analyzer to package compilations too. A package's
            // local scene index (e.g. the Test Framework harness) isn't the game's scene list.
            var trees = context.Compilation.SyntaxTrees;
            bool unity = trees.FirstOrDefault()?.Options is CSharpParseOptions options &&
                options.PreprocessorSymbolNames.Contains("UNITY_5_3_OR_NEWER");
            if (unity && !trees.Any(IsProjectFile)) return;
            var files = context.Options.AdditionalFiles.Where(f => Path.GetFileName(f.Path) == Filename).Take(2).ToArray();
            var text = files.Length == 1 ? files[0].GetText(context.CancellationToken) : null;
            var graph = text == null ? null : new Snapshot(text, context.CancellationToken);
            context.RegisterCompilationEndAction(end =>
            {
                if (graph == null || text == null)
                {
                    end.ReportDiagnostic(Diagnostic.Create(Invalid, Location.None, Filename));
                    return;
                }

                Location At(int index)
                {
                    TextSpan span = text.Lines[index].Span;
                    return Location.Create(files[0].Path, span, text.Lines.GetLinePositionSpan(span));
                }
                foreach (var issue in graph.Issues)
                    end.ReportDiagnostic(Diagnostic.Create(Rules.Single(rule => rule.Id == issue.Code), At(issue.Lines[0]),
                        issue.Lines.Skip(1).Select(At), properties: null, issue.Detail));
            });

            var compilation = context.Compilation;
            var scope = compilation.GetTypeByMetadataName("USceneGraph.SceneScope");
            var attribute = compilation.GetTypeByMetadataName("USceneGraph.SceneLifecycleAttribute");
            var instance = compilation.GetTypeByMetadataName("USceneGraph.ISceneInstance");
            var loader = compilation.GetTypeByMetadataName("USceneGraph.ISceneLoader");
            var manager = compilation.GetTypeByMetadataName("UnityEngine.SceneManagement.SceneManager");
            var addresses = compilation.GetTypeByMetadataName("UnityEngine.AddressableAssets.Addressables");
            if (scope == null && manager == null && addresses == null) return;

            bool Implements(IMethodSymbol method, INamedTypeSymbol? contract)
            {
                if (contract == null || !method.ContainingType.AllInterfaces.Contains(contract, SymbolEqualityComparer.Default))
                    return false;
                return contract.GetMembers().Any(member =>
                    SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(member), method));
            }

            bool IsHook(IMethodSymbol method)
            {
                for (IMethodSymbol? m = method; m != null; m = m.OverriddenMethod)
                    if ((attribute != null && m.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, attribute))) ||
                        Implements(m, instance) || Implements(m, loader)) return true;
                return false;
            }

            context.RegisterOperationAction(op =>
            {
                var call = (IInvocationOperation)op.Operation;
                var method = call.TargetMethod;
                if (unity && !IsProjectFile(call.Syntax.SyntaxTree)) return;
                if (method.Name == "AcquireAsync" && scope != null && SymbolEqualityComparer.Default.Equals(method.ContainingType, scope))
                {
                    if (op.ContainingSymbol is IMethodSymbol enclosing && IsHook(enclosing))
                        op.ReportDiagnostic(Diagnostic.Create(Hook, call.Syntax.GetLocation(), method.Name));
                    else if (Ignored(call))
                        op.ReportDiagnostic(Diagnostic.Create(Discarded, call.Syntax.GetLocation(), method.Name));
                }
                if (graph == null) return;
                var byAddress = addresses != null && method.Name == "LoadSceneAsync" &&
                    SymbolEqualityComparer.Default.Equals(addresses, method.ContainingType);
                if (!byAddress && (manager == null ||
                    method.Name is not ("LoadScene" or "LoadSceneAsync" or "UnloadScene" or "UnloadSceneAsync") ||
                    !SymbolEqualityComparer.Default.Equals(manager, method.ContainingType))) return;
                var target = call.Arguments.FirstOrDefault(arg => arg.Parameter?.Ordinal == 0)?.Value;
                // Addressables takes object keys. Unwrap the implicit reference conversion to a constant string.
                if (byAddress && target is IConversionOperation { IsImplicit: true, OperatorMethod: null } conversion)
                    target = conversion.Operand;
                if (target?.ConstantValue.HasValue != true) return;
                if (!(byAddress ? graph.IsLocation(target.ConstantValue.Value) : graph.IsManaged(target.ConstantValue.Value))) return;
                if (op.ContainingSymbol is IMethodSymbol caller && (Implements(caller, loader) || Implements(caller, instance))) return;
                op.ReportDiagnostic(Diagnostic.Create(Direct, target.Syntax.GetLocation(), target.ConstantValue.Value));
            }, OperationKind.Invocation);
        }

        private static bool IsProjectFile(SyntaxTree tree)
        {
            var file = tree.FilePath.Replace('\\', '/');
            return file.StartsWith("Assets/", StringComparison.Ordinal) ||
                (file.IndexOf("/Assets/", StringComparison.Ordinal) >= 0 &&
                    file.IndexOf("/PackageCache/", StringComparison.Ordinal) < 0);
        }

        private static bool Ignored(IInvocationOperation call)
        {
            if (call.TargetMethod.ReturnsVoid) return false;
            IOperation? parent = call.Parent;
            while (parent is IAwaitOperation or IConversionOperation or IParenthesizedOperation) parent = parent.Parent;
            return parent is IExpressionStatementOperation || parent is ISimpleAssignmentOperation { Target: IDiscardOperation };
        }
    }
}
