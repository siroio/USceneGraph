using System;
using System.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;
using USceneGraph.Fixtures;

namespace USceneGraph.PackageProbe
{
    // Copied into the disposable project's Editor folder. UPM owns all manifest changes.
    public static class Install
    {
        private static AddAndRemoveRequest _request;
        private static double _deadline;

        public static void Addressables()
        {
            if (!Application.isBatchMode || !TestDesktop.IsolatedRun())
                throw new InvalidOperationException("Requires the isolated test desktop.");
            _deadline = EditorApplication.timeSinceStartup + 420;
            _request = Client.AddAndRemove(new[] { "com.unity.addressables@2.9.1" }, Array.Empty<string>());
            EditorApplication.update += Poll;
        }

        private static void Poll()
        {
            if (!_request.IsCompleted && EditorApplication.timeSinceStartup < _deadline) return;
            EditorApplication.update -= Poll;
            if (_request.Status != StatusCode.Success || !_request.Result.Any(p =>
                    p.name == "com.unity.addressables" && p.version == "2.9.1"))
            {
                Debug.LogError(_request.Error?.message ?? "Addressables package resolution failed or timed out.");
                EditorApplication.Exit(1);
                return;
            }
            Debug.Log("USG-TEST UPM added com.unity.addressables@2.9.1");
            EditorApplication.Exit(0);
        }
    }
}
