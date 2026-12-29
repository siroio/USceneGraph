using System;
using System.Threading.Tasks;
using UnityEngine.UIElements;
using USceneGraph.Navigation;

namespace USceneGraph.Unity
{
    /// <summary>One UI Toolkit subtree per history entry. Parent comes from a UIDocument or Editor panel.</summary>
    public class ToolkitScreen : NavigationView
    {
        private readonly ScreenContext _context;
        private bool _detached;
        public VisualElement Root { get; }

        public ToolkitScreen(ScreenContext context, VisualElement parent, VisualElement content)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            if (parent == null) throw new ArgumentNullException(nameof(parent));
            Root = content ?? throw new ArgumentNullException(nameof(content));
            if (content.parent != null || content == parent)
                throw new ArgumentException("Create a new visual tree for each entry.", nameof(content));
            Root.style.display = DisplayStyle.None;
            Root.SetEnabled(false);
            parent.Add(content);
            Root.RegisterCallback<DetachFromPanelEvent>(Lost);
        }

        public ToolkitScreen(ScreenContext context, VisualElement parent, VisualTreeAsset template)
            : this(context, parent, template ? template.CloneTree() : throw new ArgumentNullException(nameof(template))) { }

        private void Lost(DetachFromPanelEvent evt)
        {
            if (!_detached && evt.target == Root) _context.ReportDependencyLost();
        }

        public override void SetInput(bool enabled)
        {
            if (!_detached) Root.SetEnabled(enabled);
        }

        public override void SetVisible(bool visible)
        {
            if (!_detached) Root.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }

        public override void Detach()
        {
            if (_detached) return;
            _detached = true;
            Root.UnregisterCallback<DetachFromPanelEvent>(Lost);
            Root.SetEnabled(false);
            Root.RemoveFromHierarchy();
        }
    }

    /// <summary>A small independent fallback hosted by the bootstrap document, outside managed scenes.</summary>
    public sealed class NavigationRecovery : IDisposable
    {
        private readonly VisualElement _root;
        private readonly Button _reset;
        private readonly Func<Task<NavigationResult>> _restart;
        private readonly Label _message;

        public NavigationRecovery(VisualElement bootstrap, Func<Task<NavigationResult>> restart)
        {
            _restart = restart ?? throw new ArgumentNullException(nameof(restart));
            _root = new VisualElement { name = "navigation-recovery" };
            _root.StretchToParentSize();
            _root.style.justifyContent = Justify.Center;
            _root.style.alignItems = Align.Center;
            _message = new Label("画面を復元できませんでした。");
            _root.Add(_message);
            _root.Add(_reset = new Button(Retry) { text = "起点に戻る" });
            _root.style.display = DisplayStyle.None;
            bootstrap.Add(_root);
        }

        public void Show(bool visible)
        {
            _root.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            if (visible) _root.BringToFront();
        }

        private async void Retry()
        {
            _reset.SetEnabled(false);
            try
            {
                var result = await _restart();
                if (!result.Succeeded) _message.text = result.Status.ToString();
            }
            catch (Exception error) { _message.text = error.GetType().Name; }
            finally { _reset.SetEnabled(true); }
        }

        public void Dispose()
        {
            _reset.clicked -= Retry;
            _root.RemoveFromHierarchy();
        }
    }
}
