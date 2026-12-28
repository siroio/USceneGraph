using UnityEditor;
using UnityEngine;

namespace USceneGraph.Unity.Editor
{
    [CustomPropertyDrawer(typeof(ScenePathAttribute))]
    internal sealed class ScenePathDrawer : PropertyDrawer
    {
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            var path = property.stringValue;
            var value = AssetDatabase.LoadAssetAtPath<SceneAsset>(path);
            label = EditorGUI.BeginProperty(position, label, property);
            if (!value && !string.IsNullOrEmpty(path)) label = new GUIContent("Missing scene", path);
            EditorGUI.BeginChangeCheck();
            var next = EditorGUI.ObjectField(position, label, value, typeof(SceneAsset), false);
            if (EditorGUI.EndChangeCheck()) property.stringValue = next ? AssetDatabase.GetAssetPath(next) : "";
            EditorGUI.EndProperty();
        }
    }
}
