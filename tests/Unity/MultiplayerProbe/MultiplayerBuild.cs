using System;
using System.Linq;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using USceneGraph.Fixtures;

/// <summary>隔離した検証プロジェクトにサーバー・クライアント共通の Windows Player を作成する。</summary>
public static class MultiplayerBuild
{
    /// <summary>NGO が同期するプレハブを用意し、既存のテストシーンを使ってビルドする。</summary>
    public static void Build()
    {
        if (!Application.isBatchMode || !TestDesktop.IsolatedRun()) throw new InvalidOperationException();
        var args = Environment.GetCommandLineArgs();
        var path = args[Array.IndexOf(args, "-usgOutput") + 1];
        if (!AssetDatabase.IsValidFolder("Assets/Resources")) AssetDatabase.CreateFolder("Assets", "Resources");
        var obj = new GameObject("Link", typeof(NetworkObject), typeof(ReadySignal));
        var prefab = PrefabUtility.SaveAsPrefabAsset(obj, "Assets/Resources/Link.prefab");
        UnityEngine.Object.DestroyImmediate(obj);
        if (!prefab || !prefab.GetComponent<NetworkObject>()) throw new InvalidOperationException("Network prefab");

        PlayerSettings.runInBackground = true;
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
            target = BuildTarget.StandaloneWindows64,
            locationPathName = path,
            options = BuildOptions.Development | BuildOptions.StrictMode
        });
        if (report.summary.result != BuildResult.Succeeded) throw new BuildFailedException("NGO player");
        Debug.Log("USG-TEST NGO build on non-input desktop");
    }
}
