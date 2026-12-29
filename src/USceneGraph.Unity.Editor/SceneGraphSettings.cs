using System;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    internal static class SceneGraphSettings
    {
        internal const string Path = "Project/USceneGraph";

        [SettingsProvider]
        internal static SettingsProvider Create()
        {
            VisualElement content = null;
            void Refresh()
            {
                if (content == null) return;
                var profiles = SceneGenerationProfile.All();
                content.Clear();
                var active = profiles.Count(p => p.activeForBuild);
                if (active != 1)
                    content.Add(new HelpBox(active == 0
                        ? "有効な Generation Profile がありません。生成する場合は実行用 asmdef のフォルダーに作成し、Catalog を指定してください。"
                        : "有効な Generation Profile が複数あります。Active For Build は 1 件にしてください。",
                        active == 0 ? HelpBoxMessageType.Info : HelpBoxMessageType.Error));
                foreach (var profile in profiles.OrderByDescending(p => p.activeForBuild))
                {
                    var section = new Foldout { text = AssetDatabase.GetAssetPath(profile), value = profile.activeForBuild };
                    content.Add(section);
                    try { section.Add(new Label("生成先　" + profile.Directory) { style = { whiteSpace = WhiteSpace.Normal } }); }
                    catch (InvalidOperationException error) { section.Add(new HelpBox(error.Message, HelpBoxMessageType.Error)); }
                    var row = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
                    section.Add(row);
                    row.Add(new Button(() => EditorGUIUtility.PingObject(profile)) { text = "Project で表示" });
                    var graph = new Button(() => SceneGraphWindow.ShowCatalog(profile.catalog)) { text = "Scene Graph" };
                    var nav = new Button(() => NavigationGraphWindow.Open(profile.catalog.navigation)) { text = "Navigation Graph" };
                    row.Add(graph);
                    row.Add(nav);
                    var inspector = new InspectorElement(profile);
                    inspector.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode && AssetDatabase.IsOpenForEdit(profile));
                    section.Add(inspector);
                    void Links()
                    {
                        graph.SetEnabled(profile && profile.catalog);
                        nav.SetEnabled(profile && profile.catalog && profile.catalog.navigation);
                    }
                    Links();
                    inspector.TrackSerializedObjectValue(new SerializedObject(profile), _ => Links());
                }
                if (profiles.Length == 0)
                {
                    var create = new Button(() => ProjectWindowUtil.CreateAsset(
                        ScriptableObject.CreateInstance<SceneGenerationProfile>(), "SceneGeneration.asset"))
                        { text = "Generation Profile を作成" };
                    create.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
                    content.Add(create);
                }
            }

            return new SettingsProvider(Path, SettingsScope.Project)
            {
                label = "USceneGraph",
                keywords = new System.Collections.Generic.HashSet<string>
                    { "Scene", "Navigation", "Graph", "Generation Profile", "Namespace", "Roslyn", "画面", "生成" },
                activateHandler = (_, root) =>
                {
                    var scroll = new ScrollView();
                    root.Add(scroll);
                    scroll.Add(new Button(Refresh) { text = "プロファイルを再取得" });
                    content = new VisualElement();
                    scroll.Add(content);
                    Refresh();
                },
                deactivateHandler = () => content = null
            };
        }
    }
}
