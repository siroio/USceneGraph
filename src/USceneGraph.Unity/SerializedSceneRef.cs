using System;
using UnityEngine;

namespace USceneGraph.Unity
{
    /// <summary>Unity に保存できるシーンキーと公開 ID の組。参照を保存するだけでシーンの取得は発生しない。</summary>
    [Serializable]
    public abstract class SerializedSceneRef
    {
        /// <summary>Inspector に保存された公開元のキー。</summary>
        [SerializeField] private string sceneKey = "";

        /// <summary>Inspector に保存された公開 ID。</summary>
        [SerializeField] private string exportId = "";

        /// <summary>公開元のシーンキー。</summary>
        public string SceneKey => sceneKey;

        /// <summary>公開元で登録した ID。</summary>
        public string ExportId => exportId;

        /// <summary>参照を解決するときに要求する型。</summary>
        public abstract Type Contract { get; }
    }

    /// <summary>Inspector で編集した参照を、型付きのシーン参照に変換する。</summary>
    /// <typeparam name="T">解決する公開物の契約型。</typeparam>
    [Serializable]
    public sealed class SerializedSceneRef<T> : SerializedSceneRef where T : class
    {
        /// <summary>公開物に要求する型。</summary>
        public override Type Contract => typeof(T);

        /// <summary>保存したキーと ID で作る参照。実体を取得するには別途解決が必要。</summary>
        public SceneRef<T> Value => new SceneRef<T>(SceneKey, ExportId);
    }
}
