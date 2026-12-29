using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;
using USceneGraph.Fixtures;
using USceneGraph.Unity.Editor;

namespace USceneGraph.IntegrationProbe
{
    public static class Install
    {
        private static AddAndRemoveRequest _request;
        private static double _deadline;
        private static readonly string[] Packages =
            { "com.cysharp.unitask", "com.cysharp.r3", "jp.hadashikick.vcontainer" };

        public static void PrepareView()
        {
            if (!Application.isBatchMode || !TestDesktop.IsolatedRun())
                throw new InvalidOperationException("Requires the isolated test desktop.");
            var profile = AssetDatabase.LoadAssetAtPath<SceneGenerationProfile>(Paths.Profile);
            var path = SceneGraphGenerator.CreateView(profile, "Confirm");
            var original = File.ReadAllBytes(path);
            try
            {
                SceneGraphGenerator.CreateView(profile, "Confirm");
                throw new InvalidOperationException("Replaced a user script.");
            }
            catch (IOException)
            {
                if (!original.SequenceEqual(File.ReadAllBytes(path))) throw;
            }
            Debug.Log("USG-TEST Created partial view once, duplicate refused " + path);
        }

        public static void Add()
        {
            if (!Application.isBatchMode || !TestDesktop.IsolatedRun())
                throw new InvalidOperationException("Requires the isolated test desktop.");
            var files = Directory.GetFiles(Path.GetFullPath("Archives"), "*.tgz");
            if (files.Length != Packages.Length) throw new InvalidOperationException("Missing dependency archives.");
            _deadline = EditorApplication.timeSinceStartup + 420;
            _request = Client.AddAndRemove(files.Select(file => "file:" + file.Replace('\\', '/')).ToArray(), Array.Empty<string>());
            EditorApplication.update += Poll;
        }

        private static void Poll()
        {
            if (!_request.IsCompleted && EditorApplication.timeSinceStartup < _deadline) return;
            EditorApplication.update -= Poll;
            if (_request.Status != StatusCode.Success || !Packages.All(name => _request.Result.Any(p => p.name == name)))
            {
                Debug.LogError(_request.Error?.message ?? "Package resolution failed or timed out.");
                EditorApplication.Exit(1);
                return;
            }
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(USceneGraph.Unity.UnitySceneHost).Assembly);
            Debug.Log($"USG-TEST integrations UPM {package.name}@{package.version} source={package.source}");
            foreach (var dependency in _request.Result.Where(p => Packages.Contains(p.name)))
                Debug.Log($"USG-TEST integration {dependency.name}@{dependency.version}");
            Debug.Log("USG-TEST Real navigation integrations installed");
            EditorApplication.Exit(0);
        }
    }
}
