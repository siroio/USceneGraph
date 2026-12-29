using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Compilation;

namespace USceneGraph.Unity.Editor
{
    /// <summary>The analyzer is an explicit project choice and never a player plug-in.</summary>
    public static class AnalyzerIntegration
    {
        public const string Destination = "Assets/USceneGraphAnalyzer/USceneGraph.dll";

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

        private static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
            UnityEngine.Application.platform == UnityEngine.RuntimePlatform.WindowsEditor ?
                StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }
}
