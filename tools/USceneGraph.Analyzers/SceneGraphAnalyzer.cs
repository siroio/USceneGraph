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
    /// <summary>シーンの必須依存をアセンブリ横断で検証し、所有権を迂回するコードやライフサイクル内の追加取得を検出する Roslyn アナライザー。</summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class SceneGraphAnalyzer : DiagnosticAnalyzer
    {
        /// <summary>解析対象のカタログを格納する追加ファイル名。プロジェクトに一つだけ指定する。</summary>
        public const string Filename = "Scenes.USceneGraph.additionalfile";

        /// <summary>ライフサイクル処理から自身の完了を待つ操作を禁止する診断。</summary>
        private static readonly DiagnosticDescriptor Hook = Rule("USG004", "ライフサイクル内でシーンの取得・確定・解放はできません");

        /// <summary>所有権管理を経由しないシーン操作を指摘する診断。</summary>
        private static readonly DiagnosticDescriptor Direct = Rule("USG005", "管理シーンは SceneScope を通して操作してください");

        /// <summary>取得結果を受け取っていない呼び出しを示す警告。</summary>
        private static readonly DiagnosticDescriptor Discarded = Rule("USG006", "取得結果を破棄しています。所有者と返却時点を確認してください",
            DiagnosticSeverity.Warning);

        /// <summary>解析入力の不足や形式の誤りを示す診断。</summary>
        private static readonly DiagnosticDescriptor Invalid = Rule("USG009", "解析入力を確認してください");

        /// <summary>コンパイル時に報告できる診断記述子の一覧。</summary>
        private static readonly ImmutableArray<DiagnosticDescriptor> Rules = ImmutableArray.Create(
            Rule("USG001", "必須依存が循環しています"), Rule("USG002", "自身への必須依存です"),
            Rule("USG003", "未登録のシーンです"), Hook, Direct, Discarded,
            Rule("USG007", "必須サービスを所有する依存がありません"), Invalid);

        /// <summary>同じカテゴリと書式で診断記述子を作る。</summary>
        private static DiagnosticDescriptor Rule(string code, string name, DiagnosticSeverity severity = DiagnosticSeverity.Error)
            => new(code, name, name + " ({0})", "USceneGraph", severity, true);

        /// <summary>依存の循環、未登録の参照、不正な取得などに対する診断規則。</summary>
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => Rules;

        /// <summary>コンパイル単位のグラフ検査と呼び出し検査を登録する。</summary>
        /// <param name="context">Roslyn から渡される解析コンテキスト。</param>
        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterCompilationStartAction(Start);
        }

        /// <summary>ゲームの追加ファイルを読み込む。Unity が解析対象に含める外部パッケージだけのコンパイルは除外する。</summary>
        private static void Start(CompilationStartAnalysisContext context)
        {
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
                    end.ReportDiagnostic(Diagnostic.Create(Invalid, Location.None, Filename));
                else
                    ReportIssues(end, graph, text, files[0].Path);
            });

            RegisterCallChecks(context, graph, unity);
        }

        /// <summary>循環する辺などの診断を入力ファイルの該当行に対応付け、関連行も一緒に報告する。</summary>
        private static void ReportIssues(CompilationAnalysisContext context, Snapshot graph, SourceText text, string path)
        {
        Location At(int index)
        {
            TextSpan span = text.Lines[index].Span;
            return Location.Create(path, span, text.Lines.GetLinePositionSpan(span));
        }
        foreach (var issue in graph.Issues)
            context.ReportDiagnostic(Diagnostic.Create(Rules.Single(rule => rule.Id == issue.Code), At(issue.Lines[0]),
                issue.Lines.Skip(1).Select(At), properties: null, issue.Detail));
        }

        /// <summary>参照可能な型をコンパイルごとに解決して、所有権に関わるメソッドの呼び出しを検査する。</summary>
        private static void RegisterCallChecks(CompilationStartAnalysisContext context, Snapshot? graph, bool unity)
        {
            var compilation = context.Compilation;
            var scope = compilation.GetTypeByMetadataName("USceneGraph.SceneScope");
            var attribute = compilation.GetTypeByMetadataName("USceneGraph.SceneLifecycleAttribute");
            var instance = compilation.GetTypeByMetadataName("USceneGraph.ISceneInstance");
            var loader = compilation.GetTypeByMetadataName("USceneGraph.ISceneLoader");
            var manager = compilation.GetTypeByMetadataName("UnityEngine.SceneManagement.SceneManager");
            var addresses = compilation.GetTypeByMetadataName("UnityEngine.AddressableAssets.Addressables");
            var timeline = compilation.GetTypeByMetadataName("USceneGraph.Multiplayer.SceneTimeline");
            var connections = compilation.GetTypeByMetadataName("USceneGraph.Multiplayer.SceneConnections`2");
            var session = compilation.GetTypeByMetadataName("USceneGraph.Multiplayer.SceneSession`1");
            var lobby = compilation.GetTypeByMetadataName("USceneGraph.Multiplayer.EosLobbyScenes`1");
            if (scope == null && manager == null && addresses == null && timeline == null && lobby == null) return;

            bool WaitsForScenes(IMethodSymbol method)
            {
                if (method.Name is not ("ConfirmThroughAsync" or "LeaveAsync" or "DisposeAsync")) return false;
                var owner = method.ContainingType?.OriginalDefinition;
                if (owner == null) return false;
                var same = SymbolEqualityComparer.Default;
                return method.Name switch
                {
                    "ConfirmThroughAsync" => same.Equals(owner, timeline),
                    "LeaveAsync" => same.Equals(owner, connections),
                    "DisposeAsync" => same.Equals(owner, timeline) || same.Equals(owner, connections) ||
                                      same.Equals(owner, session) || same.Equals(owner, lobby),
                    _ => false
                };
            }

            context.RegisterOperationAction(op =>
            {
                var call = (IInvocationOperation)op.Operation;
                var method = call.TargetMethod;
                if (unity && !IsProjectFile(call.Syntax.SyntaxTree)) return;
                bool acquires = method.Name is "AcquireAsync" or "RunAsync" or "HoldAsync" && scope != null &&
                    SymbolEqualityComparer.Default.Equals(method.ContainingType, scope);
                if (acquires || WaitsForScenes(method))
                {
                    if (op.ContainingSymbol is IMethodSymbol enclosing && IsHook(enclosing, attribute, instance, loader))
                        op.ReportDiagnostic(Diagnostic.Create(Hook, call.Syntax.GetLocation(), method.Name));
                    else if (acquires && Ignored(call))
                        op.ReportDiagnostic(Diagnostic.Create(Discarded, call.Syntax.GetLocation(), method.Name));
                }
                if (graph != null) CheckDirectAccess(op, call, graph, manager, addresses, loader, instance);
            }, OperationKind.Invocation);
        }

        /// <summary>対象メソッドが指定したインターフェースの実装か、明示的実装も含めて判定する。</summary>
        private static bool Implements(IMethodSymbol method, INamedTypeSymbol? contract)
        {
            if (contract == null || !method.ContainingType.AllInterfaces.Contains(contract, SymbolEqualityComparer.Default))
                return false;
            return contract.GetMembers().Any(member =>
                SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(member), method));
        }

        /// <summary>ライフサイクル属性、オーバーライド元、ローダーとシーン実体の契約を調べる。</summary>
        private static bool IsHook(IMethodSymbol method, INamedTypeSymbol? attribute,
            INamedTypeSymbol? instance, INamedTypeSymbol? loader)
        {
            for (IMethodSymbol? m = method; m != null; m = m.OverriddenMethod)
                if ((attribute != null && m.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, attribute))) ||
                    Implements(m, instance) || Implements(m, loader)) return true;
            return false;
        }

        /// <summary>管理対象のシーンを直接操作していないか調べる。Addressables の object キーは暗黙変換前の定数で判定する。</summary>
        private static void CheckDirectAccess(OperationAnalysisContext op, IInvocationOperation call,
            Snapshot graph, INamedTypeSymbol? manager, INamedTypeSymbol? addresses, INamedTypeSymbol? loader,
            INamedTypeSymbol? instance)
        {
            var method = call.TargetMethod;
            var byAddress = addresses != null && method.Name == "LoadSceneAsync" &&
                SymbolEqualityComparer.Default.Equals(addresses, method.ContainingType);
            if (!byAddress && (manager == null ||
                method.Name is not ("LoadScene" or "LoadSceneAsync" or "UnloadScene" or "UnloadSceneAsync") ||
                !SymbolEqualityComparer.Default.Equals(manager, method.ContainingType))) return;
            var target = call.Arguments.FirstOrDefault(arg => arg.Parameter?.Ordinal == 0)?.Value;
            if (byAddress && target is IConversionOperation { IsImplicit: true, OperatorMethod: null } conversion)
                target = conversion.Operand;
            if (target?.ConstantValue.HasValue != true) return;
            if (!(byAddress ? graph.IsLocation(target.ConstantValue.Value) : graph.IsManaged(target.ConstantValue.Value))) return;
            if (op.ContainingSymbol is IMethodSymbol caller && (Implements(caller, loader) || Implements(caller, instance))) return;
            op.ReportDiagnostic(Diagnostic.Create(Direct, target.Syntax.GetLocation(), target.ConstantValue.Value));
        }

        /// <summary>Unity プロジェクトの Assets 配下のソースかを判定し、PackageCache のソースを除く。</summary>
        private static bool IsProjectFile(SyntaxTree tree)
        {
            var file = tree.FilePath.Replace('\\', '/');
            return file.StartsWith("Assets/", StringComparison.Ordinal) ||
                (file.IndexOf("/Assets/", StringComparison.Ordinal) >= 0 &&
                    file.IndexOf("/PackageCache/", StringComparison.Ordinal) < 0);
        }

        /// <summary>await や暗黙変換をたどり、取得結果が式文または破棄代入で捨てられたかを調べる。</summary>
        private static bool Ignored(IInvocationOperation call)
        {
            if (call.TargetMethod.ReturnsVoid) return false;
            IOperation? parent = call.Parent;
            while (parent is IAwaitOperation or IConversionOperation or IParenthesizedOperation) parent = parent.Parent;
            return parent is IExpressionStatementOperation || parent is ISimpleAssignmentOperation { Target: IDiscardOperation };
        }
    }
}
