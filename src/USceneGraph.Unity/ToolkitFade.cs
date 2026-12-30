using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using USceneGraph.Navigation;

namespace USceneGraph.Unity
{
    /// <summary>UI Toolkit の常駐要素で画面を覆うフェード演出。画面を入れ替えるコンテナーの外側に配置する。</summary>
    public sealed class ToolkitFade : ITransitionEffect
    {
        /// <summary>画面の入れ替えに影響されない表示先。</summary>
        private readonly VisualElement _parent;

        /// <summary>透明度を変えて画面を覆う要素。</summary>
        private readonly VisualElement _cover;

        /// <summary>片道のフェードにかける時間。</summary>
        private readonly float _seconds;

        /// <summary>フェードの表示先と色、片道の時間を設定する。</summary>
        /// <param name="parent">遷移をまたいで残る親要素。</param>
        /// <param name="color">覆いに使う色。</param>
        /// <param name="seconds">覆う処理と解除処理それぞれの秒数。0 で即時切り替え。</param>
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

        /// <summary>透明な覆いを親に追加する。</summary>
        /// <param name="intent">対象の遷移。</param>
        public void Begin(NavigationIntent intent)
        {
            _cover.style.opacity = 0;
            _parent.Add(_cover);
        }

        /// <summary>フレーム更新を受け取る。フェードの進行には実時間を使う。</summary>
        /// <param name="deltaTime">前フレームからの経過秒数。</param>
        public void Update(float deltaTime) { }

        /// <summary>指定した色で画面を覆う。</summary>
        /// <param name="token">フェードのキャンセル要求。</param>
        /// <returns>画面を覆う色へのフェードを待つタスク。</returns>
        public Task CoverAsync(CancellationToken token) => FadeAsync(true, token);

        /// <summary>覆いを透明にして画面を見せる。</summary>
        /// <param name="token">フェードのキャンセル要求。</param>
        /// <returns>覆いが消えるまでのフェードを待つタスク。</returns>
        public Task RevealAsync(CancellationToken token) => FadeAsync(false, token);

        /// <summary>中断時を含めて覆いを階層から外す。</summary>
        public void Finish() => _cover.RemoveFromHierarchy();

        /// <summary>実時間から透明度を計算し、指定した向きに補間する。</summary>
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
