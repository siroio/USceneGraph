using System;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace USceneGraph.Unity.Editor
{
    /// <summary>Project Settings の USceneGraph ページで生成設定と関連するグラフへの操作を提供する。</summary>
    internal static class SceneGraphSettings
    {
        /// <summary>Unity の Project Settings 内でこのページを識別するパス。</summary>
        internal const string Path = "Project/USceneGraph";

        /// <summary>設定ページを登録し、開いたときに生成プロファイルを検索して表示する。</summary>
        [SettingsProvider]
        internal static SettingsProvider Create()
        {
            VisualElement content = null;
            void Refresh()
            {
                if (content != null) ShowProfiles(content);
            }

            return new SettingsProvider(Path, SettingsScope.Project)
            {
                label = "USceneGraph",
                keywords = new System.Collections.Generic.HashSet<string>
                    { "Scene", "Navigation", "Graph", "Generation Profile", "Namespace", "Roslyn", "画面", "生成" },
                activateHandler = (_, root) =>
                {
                    var scroll = root.Append(new ScrollView { name = "generation-settings" });
                    scroll.style.flexGrow = 1;
                    var body = scroll.contentContainer.style;
                    body.paddingLeft = body.paddingRight = 12;
                    body.paddingTop = body.paddingBottom = 8;
                    var header = scroll.Append(new VisualElement());
                    header.style.flexDirection = FlexDirection.Row;
                    header.style.alignItems = Align.Center;
                    header.style.marginBottom = 8;
                    var heading = header.Line("コード生成");
                    heading.style.flexGrow = 1;
                    heading.style.unityFontStyleAndWeight = FontStyle.Bold;
                    header.Add(new Button(Refresh) { text = "プロファイルを再取得" });
                    content = new VisualElement();
                    scroll.Add(content);
                    Refresh();
                },
                deactivateHandler = () => content = null
            };
        }

        /// <summary>プロファイルを再取得し、ビルド対象の件数に応じた警告と各プロファイルの編集欄を表示する。</summary>
        private static void ShowProfiles(VisualElement content)
        {
            var profiles = SceneGenerationProfile.All();
            content.Clear();
            var warning = content.Append(new HelpBox("", HelpBoxMessageType.Info) { name = "profile-status" });
            void UpdateWarning()
            {
                int active = profiles.Count(p => p && p.activeForBuild);
                warning.style.display = active == 1 ? DisplayStyle.None : DisplayStyle.Flex;
                warning.messageType = active > 1 ? HelpBoxMessageType.Error : HelpBoxMessageType.Info;
                warning.text = active > 1 ? "Active For Build は 1 件だけ有効にしてください。" :
                    "実行用 asmdef のフォルダーに Generation Profile を作成し、Catalog と Active For Build を設定してください。";
            }
            UpdateWarning();
            foreach (var profile in profiles.OrderByDescending(p => p.activeForBuild))
                AddProfile(content, profile, UpdateWarning);

            if (profiles.Length == 0)
            {
                var create = new Button(() => ProjectWindowUtil.CreateAsset(
                    ScriptableObject.CreateInstance<SceneGenerationProfile>(), "SceneGeneration.asset"))
                    { text = "Generation Profile を作成" };
                create.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
                content.Add(create);
            }
        }

        /// <summary>標準の Inspector を埋め込み、カタログやビルド対象の変更に合わせて関連する操作を更新する。</summary>
        private static void AddProfile(VisualElement content, SceneGenerationProfile profile, Action updateWarning)
        {
            var section = new Foldout { tooltip = AssetDatabase.GetAssetPath(profile), value = profile.activeForBuild };
            section.style.marginTop = 8;
            content.Add(section);
            try
            {
                section.Add(new Label("生成先　" + profile.Directory) { style = { whiteSpace = WhiteSpace.Normal } });
            }
            catch (InvalidOperationException error)
            {
                section.Add(new HelpBox(error.Message, HelpBoxMessageType.Error));
            }

            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            section.Add(row);
            row.Add(new Button(() => EditorGUIUtility.PingObject(profile)) { text = "Project で表示" });
            var graph = new Button(() => SceneGraphWindow.ShowCatalog(profile.catalog)) { text = "Scene Graph" };
            var nav = new Button(() => NavigationGraphWindow.Open(profile.catalog.navigation)) { text = "Navigation Graph" };
            row.Add(graph);
            row.Add(nav);
            row.style.marginBottom = 8;
            var inspector = new InspectorElement(profile);
            inspector.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode && AssetDatabase.IsOpenForEdit(profile));
            section.Add(inspector);

            void Links()
            {
                section.text = !profile ? "削除済み" : profile.name + (profile.activeForBuild ? "　ビルド対象" : "");
                graph.SetEnabled(profile && profile.catalog);
                nav.SetEnabled(profile && profile.catalog && profile.catalog.navigation);
            }
            Links();
            inspector.TrackSerializedObjectValue(new SerializedObject(profile), _ =>
            {
                Links();
                updateWarning();
            });
        }
    }
}
