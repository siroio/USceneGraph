using System;
using UnityEngine;

namespace USceneGraph.Unity
{
    /// <summary>Persistent reference data. Never serializes a scene object or acquires a lease.</summary>
    [Serializable]
    public abstract class SerializedSceneRef
    {
        [SerializeField] private string sceneKey = "";
        [SerializeField] private string exportId = "";
        public string SceneKey => sceneKey;
        public string ExportId => exportId;
        public abstract Type Contract { get; }
    }

    [Serializable]
    public sealed class SerializedSceneRef<T> : SerializedSceneRef where T : class
    {
        public override Type Contract => typeof(T);
        public SceneRef<T> Value => new SceneRef<T>(SceneKey, ExportId);
    }
}
