using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using USceneGraph.Fixtures;

namespace USceneGraph.Tests
{
    public static class SmokePlayerBuilder
    {
        public static void BuildIl2Cpp() => Build(ScriptingImplementation.IL2CPP, BuildOptions.StrictMode);

        public static void BuildAllocationProbe() =>
            Build(ScriptingImplementation.Mono2x, BuildOptions.StrictMode | BuildOptions.Development);

        // Called only from Verify.ps1 in a disposable project on a non-input desktop.
        private static void Build(ScriptingImplementation backend, BuildOptions options)
        {
            if (!Application.isBatchMode || Application.platform != RuntimePlatform.WindowsEditor ||
                !TestDesktop.IsolatedRun()) throw new InvalidOperationException("Isolated Windows batch Editor required.");
            var args = Environment.GetCommandLineArgs();
            var index = Array.IndexOf(args, "-usgOutput");
            if (index < 0 || index + 1 >= args.Length) throw new ArgumentException("Missing -usgOutput.");
            var target = NamedBuildTarget.Standalone;
            var previous = PlayerSettings.GetScriptingBackend(target);
            try
            {
                PlayerSettings.SetScriptingBackend(target, backend);
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
                    target = BuildTarget.StandaloneWindows64,
                    locationPathName = args[index + 1],
                    options = options
                });
                if (report.summary.result != BuildResult.Succeeded)
                    throw new BuildFailedException(backend + " build " + report.summary.result);
                Debug.Log($"USG-TEST {backend} build verified non-input desktop");
            }
            finally { PlayerSettings.SetScriptingBackend(target, previous); }
        }
    }
}
