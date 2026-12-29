using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using USceneGraph.Navigation;

namespace USceneGraph.Unity
{
    /// <summary>Register as a named effect on a persistent UI Toolkit overlay, outside the page container.</summary>
    public sealed class ToolkitFade : ITransitionEffect
    {
        private readonly VisualElement _parent;
        private readonly VisualElement _cover;
        private readonly float _seconds;

        public ToolkitFade(VisualElement parent, Color color, float seconds = 0.15f)
        {
            _parent = parent ?? throw new ArgumentNullException(nameof(parent));
            if (seconds < 0 || !float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
            _seconds = seconds;
            _cover = new VisualElement { name = "navigation-cover", pickingMode = PickingMode.Position };
            _cover.style.position = Position.Absolute;
            _cover.style.top = _cover.style.bottom = _cover.style.left = _cover.style.right = 0;
            _cover.style.backgroundColor = color;
        }

        public void Begin(NavigationIntent intent)
        {
            _cover.style.opacity = 0;
            _parent.Add(_cover);
        }
        public void Update(float deltaTime) { }
        public Task CoverAsync(CancellationToken token) => FadeAsync(true, token);
        public Task RevealAsync(CancellationToken token) => FadeAsync(false, token);
        public void Finish() => _cover.RemoveFromHierarchy();

        private async Task FadeAsync(bool covering, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var start = Time.realtimeSinceStartupAsDouble;
            while (_seconds > 0)
            {
                var progress = (float)((Time.realtimeSinceStartupAsDouble - start) / _seconds);
                if (progress >= 1) break;
                _cover.style.opacity = covering ? progress : 1 - progress;
                await Awaitable.NextFrameAsync(token);
            }
            _cover.style.opacity = covering ? 1 : 0;
        }
    }
}
