using UnityEditor;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    /// <summary>文字列で保存するシーンパスを Inspector 上で SceneAsset として選択するための描画処理。</summary>
    [CustomPropertyDrawer(typeof(ScenePathAttribute))]
    internal sealed class ScenePathDrawer : PropertyDrawer
    {
        /// <summary>アセットの変更時だけパスと配信 GUID を同期し、参照切れの場合は元のパスを示す。</summary>
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            var path = property.stringValue;
            var value = AssetDatabase.LoadAssetAtPath<SceneAsset>(path);
            label = EditorGUI.BeginProperty(position, label, property);
            if (!value && !string.IsNullOrEmpty(path)) label = new GUIContent("Missing scene", path);
            EditorGUI.BeginChangeCheck();
            var next = EditorGUI.ObjectField(position, label, value, typeof(SceneAsset), false);
            if (EditorGUI.EndChangeCheck())
            {
                property.stringValue = next ? AssetDatabase.GetAssetPath(next) : "";
                var owner = property.propertyPath.Substring(0, property.propertyPath.LastIndexOf('.') + 1);
                var guid = property.serializedObject.FindProperty(owner + "addressableGuid");
                if (guid != null)
                {
                    var debug = property.serializedObject.FindProperty(owner + "debugOnly");
                    guid.stringValue = debug?.boolValue == true ? "" : SceneDelivery.Find(property.stringValue).Guid ?? "";
                }
            }
            EditorGUI.EndProperty();
        }
    }
}
