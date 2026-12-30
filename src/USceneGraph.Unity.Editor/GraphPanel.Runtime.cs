using UnityEngine.UIElements;
using USceneGraph.Navigation;
using USceneGraph.Streaming;

namespace USceneGraph.Unity.Editor
{
    internal sealed partial class GraphPanel
    {
        /// <summary>画面履歴と遷移の状態を表示するタブ。</summary>
        private ActivityTab _stack;

        /// <summary>ワールドの観測と読み込み状態を表示するタブ。</summary>
        private ActivityTab _stream;

        /// <summary>利用可能な診断だけにタブを設け、シーンだけの構成では詳細の領域を確保する。</summary>
        private void SetActivityTabs(bool navigation, bool world)
        {
            SetTab(ref _stack, navigation, "画面", "stack");
            SetTab(ref _stream, world, "ワールド", "stream");
            bool tabs = navigation || world;
            var parent = tabs || _worksetTab.parent != null ? _selectionTab : (VisualElement)_sidebar;
            if (_inspector.parent != parent.contentContainer)
            {
                _inspector.RemoveFromHierarchy();
                parent.Add(_inspector);
            }
            _tabs.style.display = tabs ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>ランタイムの構成に応じてタブを追加または削除し、削除時は選択先を戻す。</summary>
        private void SetTab(ref ActivityTab tab, bool enabled, string title, string id)
        {
            if (enabled)
            {
                if (tab != null) return;
                tab = new ActivityTab(title, id, target =>
                {
                    if (Document?.Find(target) == null) return;
                    _tabs.activeTab = _selectionTab;
                    Select(target);
                });
                _tabs.Add(tab.Page);
            }
            else if (tab != null)
            {
                if (_tabs.activeTab == tab.Page) _tabs.activeTab = _selectionTab;
                tab.Page.RemoveFromHierarchy();
                tab = null;
            }
        }

        /// <summary>再生中で表示を固定していないときに、画面とワールドの状態を更新する。</summary>
        internal void ShowActivities(NavigationSnapshot navigation, WorldSnapshot world)
        {
            if (!_play || Frozen) return;
            SetActivityTabs(navigation != null, world != null);
            _stack?.Show(navigation, Document);
            _stream?.Show(world);
        }
    }
}
