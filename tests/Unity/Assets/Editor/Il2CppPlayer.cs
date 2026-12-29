using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using USceneGraph.Fixtures;

namespace USceneGraph.Tests
{
    public static class Il2CppPlayer
    {
        // Called only from Verify.ps1 in a disposable project on a non-input desktop.
        public static void Build()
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
                PlayerSettings.SetScriptingBackend(target, ScriptingImplementation.IL2CPP);
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
                    target = BuildTarget.StandaloneWindows64,
                    locationPathName = args[index + 1],
                    options = BuildOptions.StrictMode
                });
                if (report.summary.result != BuildResult.Succeeded)
                    throw new BuildFailedException("IL2CPP build " + report.summary.result);
                Debug.Log("USG-TEST IL2CPP build verified non-input desktop");
            }
            finally { PlayerSettings.SetScriptingBackend(target, previous); }
        }
    }
}
