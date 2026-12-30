using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Compilation;

namespace USceneGraph.Unity.Editor
{
    /// <summary>Unity のコンパイラーに Roslyn アナライザーを登録し、プロジェクトの解析入力が渡されているか検証する。</summary>
    public static class AnalyzerIntegration
    {
        /// <summary>Assets 配下でアナライザーを配置するパス。</summary>
        public const string Destination = "Assets/USceneGraphAnalyzer/USceneGraph.dll";

        /// <summary>DLL を取り込み、通常のプラグインとしてのロードを無効にして RoslynAnalyzer ラベルを付ける。</summary>
        /// <param name="profile">生成先を指定する設定。</param>
        /// <param name="dll">導入する USceneGraph.dll のパス。</param>
        /// <exception cref="IOException">配置先に異なる DLL がある場合。</exception>
        public static void Install(SceneGenerationProfile profile, string dll)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("編集モードでコンパイル完了後に実行してください。");
            SceneGraphGenerator.Prepare(profile, EditorUserBuildSettings.activeBuildTarget).Verify();
            if (!File.Exists(dll) || Path.GetFileName(dll) != "USceneGraph.dll" ||
                AssemblyName.GetAssemblyName(dll).Name != "USceneGraph")
                throw new ArgumentException("配布された USceneGraph.dll を指定してください。");
            if (File.Exists(Destination))
            {
                if (!File.ReadAllBytes(dll).SequenceEqual(File.ReadAllBytes(Destination)))
                    throw new IOException("別の DLL が存在します。 " + Destination);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Destination));
                File.Copy(dll, Destination);
            }
            AssetDatabase.ImportAsset(Destination, ImportAssetOptions.ForceSynchronousImport);
            var importer = AssetImporter.GetAtPath(Destination) as PluginImporter;
            if (!importer) throw new InvalidOperationException("Unity が DLL をインポートできません。");
            importer.SetCompatibleWithAnyPlatform(false);
            importer.SetCompatibleWithEditor(false);
            if (importer.GetCompatibleWithPlatform(EditorUserBuildSettings.activeBuildTarget))
                importer.SetCompatibleWithPlatform(EditorUserBuildSettings.activeBuildTarget, false);
            var asset = AssetDatabase.LoadMainAssetAtPath(Destination);
            if (!asset) throw new InvalidOperationException("Analyzer のラベルを設定できません。");
            AssetDatabase.SetLabels(asset, AssetDatabase.GetLabels(asset).Union(new[] { "RoslynAnalyzer" }).ToArray());
            importer.SaveAndReimport();
        }

        /// <summary>対象アセンブリのコンパイル設定に DLL と解析入力が適用されているか検査する。</summary>
        /// <param name="profile">対象アセンブリと生成先の設定。</param>
        public static void Verify(SceneGenerationProfile profile)
        {
            var expected = profile.Directory + "/" + GeneratedSceneFiles.Snapshot;
            var all = CompilationPipeline.GetAssemblies(AssembliesType.Editor);
            var names = profile.assemblies.Length == 0 ?
                all.Where(a => a.sourceFiles.Any(s => s.Replace('\\', '/').StartsWith("Assets/", StringComparison.Ordinal)))
                    .Select(a => a.name).ToArray() : profile.assemblies;
            if (names.Length == 0) throw new InvalidOperationException("検査対象のアセンブリがありません。");
            var missing = new List<string>();
            foreach (var name in names)
            {
                var settings = all.FirstOrDefault(a => a.name == name)?.compilerOptions;
                if (settings == null || !settings.RoslynAnalyzerDllPaths.Any(p => Same(p, Destination)) ||
                    settings.RoslynAdditionalFilePaths.Count(p => Same(p, expected)) != 1)
                    missing.Add(name);
            }
            if (missing.Count > 0)
                throw new InvalidOperationException("Analyzer または追加ファイルが未適用です。 " + string.Join(", ", missing));
            var importer = AssetImporter.GetAtPath(Destination) as PluginImporter;
            if (!importer || importer.GetCompatibleWithAnyPlatform() || importer.GetCompatibleWithEditor() ||
                importer.GetCompatibleWithPlatform(EditorUserBuildSettings.activeBuildTarget))
                throw new InvalidOperationException("Analyzer を Editor / Player のプラグインとして読み込む設定です。");
        }

        /// <summary>コンパイラー設定のパスとプロジェクト相対パスを絶対パスに揃えて照合する。</summary>
        private static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
            UnityEngine.Application.platform == UnityEngine.RuntimePlatform.WindowsEditor ?
                StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }
}
