using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    /// <summary>One active profile defines one project-wide analyzer snapshot.</summary>
    [CreateAssetMenu(menuName = "USceneGraph/Generation Profile", fileName = "SceneGeneration")]
    public sealed class SceneGenerationProfile : ScriptableObject
    {
        public SceneCatalogAsset catalog;
        public string targetNamespace = "Game.Scenes";
        [Tooltip("新規ビューを作成するときだけ使う C# テンプレート。省略時は UI Toolkit を使用します。")]
        public TextAsset viewTemplate;
        public bool includeDebug;
        [Tooltip("ビルド前に保存済みの入力と生成物を再照合します。")] public bool activeForBuild = true;
        [Tooltip("対象アセンブリへの Analyzer と追加ファイルの配布も必須にします。")]
        public bool requireAnalyzer;
        public string[] assemblies = Array.Empty<string>();

        internal static SceneGenerationProfile[] All() => AssetDatabase
            .FindAssets("t:SceneGenerationProfile", new[] { "Assets" }).Select(AssetDatabase.GUIDToAssetPath)
            .Select(AssetDatabase.LoadAssetAtPath<SceneGenerationProfile>)
            .Where(p => p).ToArray();

        internal static SceneGenerationProfile[] Active() => All().Where(p => p.activeForBuild).ToArray();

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

    internal sealed class SceneBuildCheck : IPreprocessBuildWithReport
    {
        public int callbackOrder => -500;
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

    [CustomEditor(typeof(SceneGenerationProfile))]
    internal sealed class SceneGenerationInspector : UnityEditor.Editor
    {
        private string _status;
        private MessageType _severity;
        private int _line = 1;

        public override void OnInspectorGUI()
        {
            var profile = (SceneGenerationProfile)target;
            DrawDefaultInspector();
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling))
            {
                EditorGUILayout.Space();
                EditorGUILayout.HelpBox("保存済みのカタログとシーンから、このアセットの隣の Generated に出力します。", MessageType.Info);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("生成")) Execute(() => SceneGraphGenerator.Generate(profile));
                    if (GUILayout.Button("照合")) Execute(() => SceneGraphGenerator.Verify(profile,
                        EditorUserBuildSettings.activeBuildTarget, EditorUserBuildSettings.development));
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    _line = EditorGUILayout.IntField("診断の行番号", _line);
                    if (GUILayout.Button("グラフで表示")) Execute(() => SceneGraphGenerator.Reveal(profile, _line));
                }
                if (GUILayout.Button("Roslyn の適用範囲を確認")) Execute(() => AnalyzerIntegration.Verify(profile));
                if (GUILayout.Button("Analyzer DLL を導入…"))
                {
                    var path = EditorUtility.OpenFilePanel("USceneGraph.dll を選択", "", "dll");
                    if (!string.IsNullOrEmpty(path)) Execute(() => AnalyzerIntegration.Install(profile, path));
                }
            }
            if (!string.IsNullOrEmpty(_status)) EditorGUILayout.HelpBox(_status, _severity);
        }

        private void Execute(Action action)
        {
            try { action(); _status = "完了"; _severity = MessageType.Info; }
            catch (Exception error) { _status = error.Message; _severity = MessageType.Error; }
        }
    }
}
