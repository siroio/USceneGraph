using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    /// <summary>型付き API とプロジェクト共通の解析入力を生成するための設定。ビルド用に有効な設定は一つにする。</summary>
    [CreateAssetMenu(menuName = "USceneGraph/Generation Profile", fileName = "SceneGeneration")]
    public sealed class SceneGenerationProfile : ScriptableObject
    {
        /// <summary>コード生成の元になる保存済みシーンカタログ。</summary>
        public SceneCatalogAsset catalog;

        /// <summary>生成した型を配置する C# の名前空間。</summary>
        public string targetNamespace = "Game.Scenes";

        /// <summary>新しいビューを作成するときに使うテンプレート。未指定なら UI Toolkit 用の既定実装を使う。</summary>
        [Tooltip("新規ビューを作成するときだけ使う C# テンプレート。省略時は UI Toolkit を使用します。")]
        public TextAsset viewTemplate;

        /// <summary>デバッグ専用シーンを含む開発ビルド向けに生成するか。</summary>
        public bool includeDebug;

        /// <summary>ビルド前に保存された入力と生成済みファイルを照合するか。</summary>
        [Tooltip("ビルド前に保存済みの入力と生成物を再照合します。")] public bool activeForBuild = true;

        /// <summary>ビルド前にアナライザーと追加ファイルの配布も検証するか。</summary>
        [Tooltip("対象アセンブリへの Analyzer と追加ファイルの配布も必須にします。")]
        public bool requireAnalyzer;

        /// <summary>検証するアセンブリ名。空の場合は Assets 内にソースがあるアセンブリを対象にする。</summary>
        public string[] assemblies = Array.Empty<string>();

        /// <summary>プロジェクトの Assets に保存された生成プロファイルを列挙する。</summary>
        internal static SceneGenerationProfile[] All() => AssetDatabase
            .FindAssets("t:SceneGenerationProfile", new[] { "Assets" }).Select(AssetDatabase.GUIDToAssetPath)
            .Select(AssetDatabase.LoadAssetAtPath<SceneGenerationProfile>)
            .Where(p => p).ToArray();

        /// <summary>ビルド時に検査する指定のプロファイルだけを返す。</summary>
        internal static SceneGenerationProfile[] Active() => All().Where(p => p.activeForBuild).ToArray();

        /// <summary>実行用コードと同じ場所にプロファイルが保存されていることを確認し、生成先を返す。</summary>
        internal string Directory
        {
            get
            {
                var path = AssetDatabase.GetAssetPath(this);
                if (!path.StartsWith("Assets/", StringComparison.Ordinal) || path.Split('/').Any(segment =>
                    segment is "." or ".." || segment.Equals("Editor", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("プロファイルは Assets 配下の実行用コードと同じフォルダーに保存してください。");
                return path.Substring(0, path.LastIndexOf('/')) + "/Generated";
            }
        }
    }

    /// <summary>Player のビルド前に有効なプロファイルと生成済みファイルを検証する。</summary>
    internal sealed class SceneBuildCheck : IPreprocessBuildWithReport
    {
        /// <summary>ほかのビルド準備に先立って生成結果を検査する順番。</summary>
        public int callbackOrder => -500;

        /// <summary>有効なプロファイルが一件の場合に、ビルド対象と開発ビルドの条件を照合する。複数指定はエラーにする。</summary>
        public void OnPreprocessBuild(BuildReport report)
        {
            try
            {
                var profiles = SceneGenerationProfile.Active();
                if (profiles.Length > 1) throw new InvalidOperationException("有効な Generation Profile は 1 件にしてください。");
                if (profiles.Length == 0) return;
                SceneGraphGenerator.Verify(profiles[0], report.summary.platform,
                    (report.summary.options & BuildOptions.Development) != 0);
            }
            catch (Exception error)
            {
                throw new BuildFailedException("USG009 " + error.Message);
            }
        }
    }

    /// <summary>生成プロファイルの検証、ファイル生成、Roslyn 連携を Inspector から操作する編集画面。</summary>
    [CustomEditor(typeof(SceneGenerationProfile))]
    internal sealed class SceneGenerationInspector : UnityEditor.Editor
    {
        /// <summary>直前の操作の結果として表示するメッセージ。</summary>
        private string _status;

        /// <summary>成功と失敗を区別するメッセージ種別。</summary>
        private MessageType _severity;

        /// <summary>診断からグラフへ戻るための追加ファイルの行番号。</summary>
        private int _line = 1;

        /// <summary>Roslyn の設定と診断操作を展開しているか。</summary>
        private bool _diagnostics;

        /// <summary>プロファイルの項目と、検証や生成を明示的に実行する操作を表示する。</summary>
        public override void OnInspectorGUI()
        {
            var profile = (SceneGenerationProfile)target;
            DrawDefaultInspector();
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling))
            {
                EditorGUILayout.Space(8);
                var generate = new GUIContent("生成", "保存済みのカタログとシーンから、アセットの隣の Generated に出力します。");
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(generate)) Execute(() => SceneGraphGenerator.Generate(profile));
                    if (GUILayout.Button("照合")) Execute(() => SceneGraphGenerator.Verify(profile,
                        EditorUserBuildSettings.activeBuildTarget, EditorUserBuildSettings.development));
                }
                EditorGUILayout.Space(8);
                _diagnostics = EditorGUILayout.Foldout(_diagnostics, "診断と Roslyn", true);
                if (_diagnostics)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        _line = Mathf.Max(1, EditorGUILayout.IntField("診断の行番号", _line));
                        if (GUILayout.Button("グラフで表示")) Execute(() => SceneGraphGenerator.Reveal(profile, _line));
                    }
                    if (GUILayout.Button("Roslyn の適用範囲を確認")) Execute(() => AnalyzerIntegration.Verify(profile));
                    if (GUILayout.Button("Analyzer DLL を導入…"))
                    {
                        var path = EditorUtility.OpenFilePanel("USceneGraph.dll を選択", "", "dll");
                        if (!string.IsNullOrEmpty(path)) Execute(() => AnalyzerIntegration.Install(profile, path));
                    }
                }
            }
            if (!string.IsNullOrEmpty(_status)) EditorGUILayout.HelpBox(_status, _severity);
        }

        /// <summary>Inspector で開始した操作を実行し、完了または例外の内容を表示する。</summary>
        private void Execute(Action action)
        {
            try
            {
                action();
                _status = "完了";
                _severity = MessageType.Info;
            }
            catch (Exception error)
            {
                _status = error.Message;
                _severity = MessageType.Error;
            }
        }
    }
}
