using UnityEngine.UIElements;
using USceneGraph.Navigation;
using USceneGraph.Streaming;

namespace USceneGraph.Unity.Editor
{
    internal sealed partial class GraphPanel
    {
        private ActivityTab _stack, _stream;

        private void SetActivityTabs(bool navigation, bool world)
        {
            SetTab(ref _stack, navigation, "画面", "stack");
            SetTab(ref _stream, world, "ワールド", "stream");
            // Keep the full height of the scene inspector for a scene-only project.
            bool tabs = navigation || world;
            var parent = tabs || _worksetTab.parent != null ? _selectionTab : (VisualElement)_sidebar;
            if (_inspector.parent != parent.contentContainer)
            {
                _inspector.RemoveFromHierarchy();
                parent.Add(_inspector);
            }
            _tabs.style.display = tabs ? DisplayStyle.Flex : DisplayStyle.None;
        }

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

        internal void ShowActivities(NavigationSnapshot navigation, WorldSnapshot world)
        {
            if (!_play || Frozen) return;
            SetActivityTabs(navigation != null, world != null);
            _stack?.Show(navigation, Document);
            _stream?.Show(world);
        }
    }
}
