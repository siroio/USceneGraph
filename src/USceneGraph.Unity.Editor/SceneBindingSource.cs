using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine.UIElements;
using USceneGraph.Navigation;

namespace USceneGraph.Unity.Editor
{
    /// <summary>検証済みの型名とエスケープした文字列から、カタログを利用するための C# ソースを組み立てる。</summary>
    internal sealed class SceneBindingSource
    {
        /// <summary>生成コードの識別子として検証した出力先の名前空間。</summary>
        private readonly string _namespace;

        /// <summary>キーを識別子に変換した後の名前の衝突を検出する集合。</summary>
        private readonly HashSet<string> _identifiers = new(StringComparer.Ordinal);

        /// <summary>この生成中に解決した完全修飾名と CLR 型の対応。</summary>
        private readonly Dictionary<string, Type> _types = new(StringComparer.Ordinal);

        /// <summary>型付きのシーンキー、公開値、画面操作を宣言するコードの出力先。</summary>
        private readonly StringBuilder _members = new();

        /// <summary>カタログのシーン定義を構築するコードの出力先。</summary>
        private readonly StringBuilder _scenes = new();

        /// <summary>サービスと提供元を登録するコードの出力先。</summary>
        private readonly StringBuilder _services = new();

        /// <summary>セッションと画面の既定の実装を登録するコードの出力先。</summary>
        private readonly StringBuilder _register = new();

        /// <summary>生成する UI Toolkit ビューの親要素の型名。</summary>
        private const string Element = "global::UnityEngine.UIElements.VisualElement";

        /// <summary>生成する画面遷移コードから参照するカタログの型名。</summary>
        private const string Asset = "global::USceneGraph.Unity.NavigationCatalogAsset";

        /// <summary>生成した定義を開始する Unity ホストの型名。</summary>
        private const string Host = "global::USceneGraph.Unity.UnitySceneHost";

        /// <summary>出力先が空でないことを確認し、名前空間を C# で表記できる形にする。</summary>
        internal SceneBindingSource(string name)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("名前空間が空です。");
            _namespace = Qualified(name);
        }

        /// <summary>生成する識別子の先頭に使える文字か判定する。</summary>
        private static bool Letter(char c) => c == '_' || char.IsLetter(c);

        /// <summary>生成する識別子の二文字目以降に使える文字か判定する。</summary>
        private static bool Valid(char c) => Letter(c) || char.IsDigit(c);

        /// <summary>修飾名を要素ごとに検証し、C# の予約語と衝突しない形に変換する。</summary>
        private static string Qualified(string name)
        {
            var parts = name.Split('.');
            if (parts.Any(s => s.Length == 0 || !Letter(s[0]) || !s.All(Valid)))
                throw new ArgumentException("使用できない名前空間または型名です。 " + name);
            return string.Join(".", parts.Select(part => "@" + part));
        }

        /// <summary>実際の CLR 型を一意に解決し、生成側から参照できる完全修飾名を返す。</summary>
        private string TypeName(string name, bool reference = false)
        {
            if (!_types.TryGetValue(name, out var type))
            {
                var matches = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic)
                    .Select(a => a.GetType(name, false)).Where(t => t != null).Distinct().ToArray();
                if (matches.Length != 1) throw new ArgumentException("型を一意に解決できません。 " + name);
                _types.Add(name, type = matches[0]);
            }
            if (!type.IsVisible || type == typeof(void) || type.IsGenericType || type.IsByRef || type.IsPointer ||
                (type.IsAbstract && type.IsSealed) || reference && type.IsValueType)
                throw new ArgumentException("生成対象には公開された具象型または契約型を指定してください。 " + name);
            if (type.IsArray && type.GetArrayRank() == 1) return TypeName(type.GetElementType().FullName) + "[]";
            return "global::" + Qualified(type.FullName.Replace('+', '.'));
        }

        /// <summary>接頭辞を付けてシーンや画面の ID を C# の識別子に変換する。</summary>
        private static string Identifier(string prefix, string id) =>
            prefix + "_" + new string(id.Select(c => Valid(c) ? c : '_').ToArray());

        /// <summary>変換した識別子を登録し、既に使用済みなら生成前にエラーにする。</summary>
        private string Symbol(string prefix, string id)
        {
            string member = Identifier(prefix, id);
            if (!_identifiers.Add(member)) throw new ArgumentException("生成する識別子が重複します。 " + member);
            return member;
        }

        /// <summary>カタログの値を引用符や改行を含めて安全な C# 文字列リテラルに変換する。</summary>
        private static string Literal(string value)
        {
            var result = new StringBuilder("\"");
            foreach (char c in value)
                if (c is '"' or '\\') result.Append('\\').Append(c);
                else if (char.IsControl(c) || c is '\u2028' or '\u2029' || char.IsSurrogate(c))
                    result.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else result.Append(c);
            return result.Append('"').ToString();
        }

        /// <summary>依存するシーンのキーを初期化する配列式を生成する。</summary>
        private static string Keys(IEnumerable<SceneKey> keys) =>
            "new global::USceneGraph.SceneKey[] { " + string.Join(", ", keys.Select(k => Literal(k.Value))) + " }";

        /// <summary>一つのシーンについて型付きキーと読み込み元、必須依存の定義を出力する。</summary>
        internal void Scene(SceneDefinition item)
        {
            string key = Symbol("Scene", item.Key.Value);
            _members.AppendLine($"        public static readonly global::USceneGraph.SceneKey {key} = new global::USceneGraph.SceneKey({Literal(item.Key.Value)});");
            string locator = item.LocationKey == null ? $"ForAsset({key}, {Literal(item.AssetId)}" :
                $"ForLocation({key}, {Literal(item.AssetId)}, {Literal(item.LocationKey)}";
            _scenes.AppendLine($"                    global::USceneGraph.SceneDefinition.{locator}, {Keys(item.Requires)})" +
                FormattableString.Invariant($".WithPreload({item.EstimatedMiB}, {item.PreloadPriority}, {Keys(item.PreloadTargets)}),"));
        }

        /// <summary>シーンが公開する値に対応した型付きの参照を出力する。</summary>
        internal void Export(string scene, string export, string contract) =>
            Reference(Symbol("Export", scene + "_" + export), scene, export, contract);

        /// <summary>シーンキーと公開 ID を指定して値にアクセスするための宣言を出力する。</summary>
        private void Reference(string name, string scene, string export, string contract)
        {
            var type = "global::USceneGraph.SceneRef<" + TypeName(contract, true) + ">";
            _members.AppendLine($"        public static readonly {type} {name} = new {type}({Literal(scene)}, {Literal(export)});");
        }

        /// <summary>サービス名、提供シーン、利用側を結ぶ定義を出力する。</summary>
        internal void Service(SceneService service)
        {
            Reference(Symbol("Service", service.Name), service.Provider.Value, service.ExportId, service.Contract);
            _services.AppendLine($"                    new global::USceneGraph.SceneService({Literal(service.Name)}, " +
                $"{Literal(service.Provider.Value)}, {Literal(service.ExportId)}, {Literal(service.Contract)}, {Keys(service.RequiredBy)}),");
        }

        /// <summary>生成コードから参照する画面遷移 API の名前空間。</summary>
        private const string Nav = "global::USceneGraph.Navigation.";

        /// <summary>画面遷移を組み立てるプログラムの型名。</summary>
        private const string Program = "global::USceneGraph.Unity.NavigationProgram";

        /// <summary>画面やセッションの実装を登録するオブジェクトの型名。</summary>
        private const string Bindings = "global::USceneGraph.Unity.NavigationBindings";

        /// <summary>自動生成する引数型またはカタログで明示された引数型の名前を返す。</summary>
        private string Parameter(NavigationCatalogAsset.ScreenSpec spec) =>
            spec.generateArguments ? Identifier("Nav", spec.id) + ".Parameter" : TypeName(spec.arguments);

        /// <summary>対象の切り替えや再コンパイルで更新される Player 用のアセンブリ名の集合。</summary>
        private static readonly Lazy<HashSet<string>> PlayerAssemblies = new(() =>
            new HashSet<string>(CompilationPipeline.GetAssemblies(AssembliesType.PlayerWithoutTestAssemblies)
                .Select(a => a.name), StringComparer.Ordinal));

        /// <summary>Editor 上でビューの型とコンストラクターを検証し、Player では直接生成できるようにする。</summary>
        internal static Type ViewType(NavigationCatalogAsset.ScreenSpec screen, MonoScript script)
        {
            var type = script.GetClass();
            if (type == null || !type.IsVisible || type.IsAbstract || type.IsGenericType ||
                !typeof(NavigationView).IsAssignableFrom(type))
                throw new ArgumentException(screen.id + " には公開された NavigationView の実装を指定してください。");
            if (!PlayerAssemblies.Value.Contains(type.Assembly.GetName().Name))
                throw new ArgumentException(screen.id + " のビューは現在の Player ビルドに含まれるアセンブリに置いてください。");
            foreach (var ctor in type.GetConstructors())
            {
                var args = ctor.GetParameters();
                if (args.Length != 3 || args[0].ParameterType != typeof(ScreenContext) ||
                    args[2].ParameterType != typeof(VisualElement)) continue;
                var value = args[1].ParameterType;
                if (screen.generateArguments
                    ? Attribute.GetCustomAttribute(value, typeof(NavigationParameterAttribute)) is NavigationParameterAttribute parameter &&
                        parameter.Screen == screen.id
                    : value.FullName == screen.arguments) return type;
            }
            throw new ArgumentException(screen.id + " のビューに (ScreenContext, 引数型, VisualElement) の公開コンストラクターが必要です。");
        }

        /// <summary>画面 ID をビューファイルと生成クラスで共通の名前に変換する。</summary>
        internal static string ViewName(string id) => Identifier("Nav", id);

        /// <summary>プロジェクト固有の雛形がない場合に使う最小限の UI Toolkit ビュー。</summary>
        private const string StarterView =
            "using UnityEngine.UIElements;\nusing USceneGraph.Navigation;\nusing USceneGraph.Unity;\n\n" +
            "namespace #NAMESPACE#\n{\n    public static partial class SceneBindings\n    {\n" +
            "        public static partial class #SCRIPTNAME#\n        {\n" +
            "            #REGISTER#\n\n" +
            "            public static NavigationView CreateView(ScreenContext context, #ARGUMENTS# arguments, VisualElement parent)\n" +
            "            {\n                var page = new VisualElement();\n                page.Add(new Label(Id));\n" +
            "                return new ToolkitScreen(context, parent, page);\n            }\n        }\n    }\n}\n";

        /// <summary>必須の置換位置を確認し、指定した画面の名前と引数を雛形へ反映する。</summary>
        internal (string Name, string Content) View(NavigationCatalogAsset.ScreenSpec screen, string template = null)
        {
            template ??= StarterView;
            if (!template.Contains("#NAMESPACE#") || !template.Contains("#SCRIPTNAME#") || !template.Contains("#ARGUMENTS#"))
                throw new ArgumentException("ビューの雛形には #NAMESPACE#、#SCRIPTNAME#、#ARGUMENTS# が必要です。");
            var name = ViewName(screen.id);
            var register = $"static partial void Register({Bindings} bindings, {Element} parent) =>\n" +
                "                Bind(bindings, (context, args) => CreateView(context, args, parent));";
            var source = template.Replace("#NAMESPACE#", _namespace).Replace("#SCRIPTNAME#", name)
                .Replace("#ARGUMENTS#", Parameter(screen)).Replace("#REGISTER#", register);
            return (name, source);
        }

        /// <summary>通常画面とモーダルで異なる引数型と結果型を含む型名を組み立てる。</summary>
        private string PageType(NavigationCatalogAsset.ScreenSpec spec)
        {
            var result = spec.Modal ? spec.result : spec.backResult;
            return (spec.Modal ? "Dialog" : "Screen") + "<" + Parameter(spec) +
                (string.IsNullOrEmpty(result) ? "" : ", " + TypeName(result)) + ">";
        }

        /// <summary>セッションを取得し、既定の実装を登録するためのコードを出力する。</summary>
        internal void Session(NavigationCatalogAsset.SessionSpec spec)
        {
            var name = Symbol("Session", spec.id);
            var binder = Symbol("BindSession", spec.id);
            var args = string.IsNullOrWhiteSpace(spec.arguments) ? null : TypeName(spec.arguments);
            var kind = args == null ? "Session" : "Session<" + args + ">";
            var identity = args == null ? "" : $", global::System.Func<{args}, object> identity = null";
            _register.AppendLine($"            if (!bindings.HasSession({Literal(spec.id)})) {binder}(bindings, null);");
            _members.AppendLine($"        public static {Nav}{kind} {name}({Program} program) => program.{kind}({Literal(spec.id)});")
                .AppendLine($"        public static {Bindings} {binder}({Bindings} bindings, global::System.Func<{Nav}NavigationNode> lifecycle{identity}) =>")
                .AppendLine($"            bindings.{kind}({Literal(spec.id)}, lifecycle{(args == null ? "" : ", identity")});");
        }

        /// <summary>画面の型、ビューの登録処理、遷移可能な画面へのアクセサーを出力する。</summary>
        internal void Screen(NavigationCatalogAsset.ScreenSpec spec, IEnumerable<NavigationCatalogAsset.ScreenSpec> exits = null)
        {
            var symbol = Symbol(spec.Modal ? "Dialog" : "Screen", spec.id);
            var section = Symbol("Nav", spec.id);
            var kind = PageType(spec);
            var input = Parameter(spec);
            var id = Literal(spec.id);
            if (spec.viewScript)
            {
                var type = TypeName(ViewType(spec, spec.viewScript).FullName);
                _register.AppendLine($"            if (!bindings.HasScreen({section}.Id))")
                    .AppendLine($"                {section}.Bind(bindings, (context, args) => new {type}(context, args, parent));");
            }
            else _register.AppendLine($"            if (!bindings.HasScreen({section}.Id)) {section}.RegisterView(bindings, parent);");
            _members.AppendLine($"        public static {Nav}{kind} {symbol}({Program} program) => program.{kind}({id});")
                .AppendLine($"        public static partial class {section}")
                .AppendLine("        {")
                .AppendLine($"            public const string Id = {id};")
                .AppendLine($"            static partial void Register({Bindings} bindings, {Element} parent);")
                .AppendLine($"            internal static void RegisterView({Bindings} bindings, {Element} parent) => Register(bindings, parent);");
            if (spec.generateArguments)
                _members.AppendLine("            [global::USceneGraph.Unity.NavigationParameter(Id)]")
                    .AppendLine("            public sealed partial class Parameter { }");
            _members.AppendLine($"            public abstract partial class View : {Nav}NavigationView")
                .AppendLine("            {")
                .AppendLine($"                protected {Nav}ScreenContext Context {{ get; }}")
                .AppendLine($"                protected {input} Arguments {{ get; }}")
                .AppendLine($"                protected View({Nav}ScreenContext context, {input} arguments)")
                .AppendLine("                { Context = context; Arguments = arguments; }")
                .AppendLine("            }")
                .AppendLine($"            public static {Bindings} Bind({Bindings} bindings,")
                .AppendLine($"                global::System.Func<{Nav}ScreenContext, {input}, {Nav}NavigationView> create,")
                .AppendLine($"                global::System.Func<{Nav}NavigationNode> lifecycle = null,")
                .Append($"                global::System.Func<{Nav}ScreenResource> prepare = null");
            if (!spec.Modal) _members.Append($", global::System.Func<{input}> defaultArguments = null");
            var defaults = spec.Modal ? "" : spec.generateArguments ? ", defaultArguments ?? (() => new Parameter())" : ", defaultArguments";
            _members.AppendLine(") =>")
                .AppendLine($"                bindings.{kind}(Id, create, lifecycle, prepare{defaults});")
                .AppendLine("            public static class Next")
                .AppendLine("            {");
            var calls = new List<string>();
            foreach (var next in (exits ?? Array.Empty<NavigationCatalogAsset.ScreenSpec>()).OrderBy(s => s.id, StringComparer.Ordinal))
            {
                var accessor = Identifier("To", next.id);
                _members.AppendLine($"                public static {Nav}{PageType(next)} {accessor}({Program} program) => {Identifier("Screen", next.id)}(program);");
                calls.Add(accessor + "(program)");
            }
            _members.AppendLine($"                public static {Nav}ScreenDefinition[] All({Program} program) =>")
                .AppendLine($"                    new {Nav}ScreenDefinition[] {{ {string.Join(", ", calls)} }};")
                .AppendLine("            }")
                .AppendLine("        }");
        }

        /// <summary>登録されたビューとセッションから画面遷移を構成する生成コードを返す。</summary>
        private string NavigationFactory()
        {
            if (_register.Length == 0) return "";
            return new StringBuilder()
                .AppendLine($"        static partial void ConfigureNavigation({Bindings} bindings, {Element} parent);")
                .AppendLine($"        static partial void ConfigureProgram({Program} program);")
                .AppendLine($"        public static {Program} CreateNavigation({Asset} asset,")
                .AppendLine($"            global::USceneGraph.SceneCatalog catalog, {Element} parent,")
                .AppendLine($"            global::System.Action<{Bindings}> configure = null)")
                .AppendLine("        {")
                .AppendLine("            if (!asset) throw new global::System.ArgumentNullException(nameof(asset));")
                .AppendLine("            if (parent == null) throw new global::System.ArgumentNullException(nameof(parent));")
                .AppendLine($"            var bindings = new {Bindings}();")
                .AppendLine("            configure?.Invoke(bindings);")
                .AppendLine("            ConfigureNavigation(bindings, parent);")
                .Append(_register)
                .AppendLine("            var program = asset.Bind(bindings, catalog);")
                .AppendLine("            ConfigureProgram(program);")
                .AppendLine("            return program;")
                .AppendLine("        }")
                .AppendLine($"        public static {Program} StartNavigation({Host} host,")
                .AppendLine($"            {Asset} asset, {Element} parent, global::System.Action<{Bindings}> configure = null,")
                .AppendLine($"            global::System.Action<{Program}> beforeStart = null, bool handleCancel = true)")
                .AppendLine("        {")
                .AppendLine("            var program = CreateNavigation(asset, host.Runtime.Catalog, parent, configure);")
                .AppendLine("            beforeStart?.Invoke(program);")
                .AppendLine("            host.StartNavigation(program, handleCancel ? parent : null);")
                .AppendLine("            return program;")
                .AppendLine("        }").ToString();
        }

        /// <summary>各定義とファクトリーを名前空間内で一つの生成ファイルにまとめる。</summary>
        internal string Build(SceneCatalog catalog)
        {
            var limits = catalog.PreloadLimits;
            return new StringBuilder("// <auto-generated/>\n")
                .AppendLine("namespace " + _namespace).AppendLine("{")
                .AppendLine("    public static partial class SceneBindings").AppendLine("    {")
                .Append(_members).AppendLine().Append(NavigationFactory())
                .AppendLine("        public static global::USceneGraph.SceneCatalog CreateCatalog() =>")
                .AppendLine("            new global::USceneGraph.SceneCatalog(new global::USceneGraph.SceneDefinition[]")
                .AppendLine("                {").Append(_scenes).AppendLine("                },")
                .AppendLine(FormattableString.Invariant($"                new global::USceneGraph.ScenePreloadLimits({limits.Depth}, {limits.MaxScenes}, {limits.BudgetMiB}),"))
                .AppendLine("                new global::USceneGraph.SceneService[]")
                .AppendLine("                {").Append(_services).AppendLine("                });")
                .AppendLine("    }").AppendLine("}").ToString();
        }
    }
}
