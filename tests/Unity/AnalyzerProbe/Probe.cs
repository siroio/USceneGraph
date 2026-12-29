using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using USceneGraph.Fixtures;
using USceneGraph.Unity.Editor;

namespace USceneGraph.Probe
{
    public static class Probe
    {
        private static SceneGenerationProfile Profile()
        {
            if (!Application.isBatchMode || (Application.platform == RuntimePlatform.WindowsEditor && !TestDesktop.IsolatedRun()))
                throw new InvalidOperationException("Use the non-input verification desktop.");
            return AssetDatabase.LoadAssetAtPath<SceneGenerationProfile>(Paths.Profile);
        }

        public static void Install()
        {
            var profile = Profile();
            var args = Environment.GetCommandLineArgs();
            AnalyzerIntegration.Install(profile, args[Array.IndexOf(args, "-usgAnalyzer") + 1]);
            Debug.Log("USG-TEST Installed analyzer");
        }

        public static void Check()
        {
            var profile = Profile();
            SceneGraphGenerator.Verify(profile, EditorUserBuildSettings.activeBuildTarget, false);
            profile.assemblies = profile.assemblies.Append("Assembly-CSharp-Editor").ToArray();
            foreach (var item in CompilationPipeline.GetAssemblies().Where(a => profile.assemblies.Contains(a.name)))
                Debug.Log("USG-TEST compiler " + item.name + " analyzer=" +
                    string.Join(",", item.compilerOptions.RoslynAnalyzerDllPaths.Where(p => p.Contains("USceneGraph"))) +
                    " additional=" + string.Join(",", item.compilerOptions.RoslynAdditionalFilePaths));
            AnalyzerIntegration.Verify(profile);
            Debug.Log("USG-TEST Analyzer verified");
        }
    }
}
