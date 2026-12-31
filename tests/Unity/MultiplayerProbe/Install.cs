using System;
using System.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;
using USceneGraph.Fixtures;

namespace USceneGraph.MultiplayerProbe
{
    /// <summary>検証専用プロジェクトでのみ SDK を Unity Package Manager に登録する。</summary>
    public static class Install
    {
        /// <summary>UPM の完了を待つための要求。</summary>
        private static AddAndRemoveRequest _request;

        /// <summary>依存解決を待てる終了時刻。</summary>
        private static double _deadline;

        /// <summary>今回のプロジェクトで EOS のネイティブ実装も検証するか。</summary>
        private static bool _withEos;

        /// <summary>NGO 単体、または NGO と EOS の同時利用を準備する。</summary>
        public static void Packages()
        {
            if (!Application.isBatchMode || !TestDesktop.IsolatedRun()) throw new InvalidOperationException();
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(SceneRuntime).Assembly);
            Debug.Log($"USG-TEST network UPM {package.name}@{package.version} source={package.source}");
            _withEos = Environment.GetCommandLineArgs().Contains("-usgEos");
            const string ngo = "com.unity.netcode.gameobjects@2.13.0";
            var packages = _withEos
                ? new[] { ngo, "com.unity.modules.unitywebrequest@1.0.0", "file:../com.playeveryware.eos-6.3.2.tgz" }
                : new[] { ngo };
            _deadline = EditorApplication.timeSinceStartup + 420;
            _request = Client.AddAndRemove(packages, Array.Empty<string>());
            EditorApplication.update += Poll;
        }

        /// <summary>指定したバージョンが使用できることを確認して Editor を終了する。</summary>
        private static void Poll()
        {
            if (!_request.IsCompleted && EditorApplication.timeSinceStartup < _deadline) return;
            EditorApplication.update -= Poll;
            if (_request.Status != StatusCode.Success ||
                !_request.Result.Any(p => p.name == "com.unity.netcode.gameobjects" && p.version == "2.13.0") ||
                (_withEos && !_request.Result.Any(p => p.name == "com.playeveryware.eos" && p.version == "6.3.2")))
            {
                Debug.LogError(_request.Error?.message ?? "Could not resolve multiplayer dependencies.");
                EditorApplication.Exit(1);
                return;
            }
            Debug.Log($"USG-TEST UPM ready NGO 2.13.0 EOS={_withEos}");
            EditorApplication.Exit(0);
        }
    }
}
