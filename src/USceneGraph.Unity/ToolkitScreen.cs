using System;
using System.Threading.Tasks;
using UnityEngine.UIElements;
using USceneGraph.Navigation;

namespace USceneGraph.Unity
{
    /// <summary>履歴ごとに UI Toolkit の要素ツリーを一つ所有するビュー。親には UIDocument や Editor パネルの要素を使える。</summary>
    public class ToolkitScreen : NavigationView
    {
        /// <summary>予定外にパネルから外れた場合の通知先。</summary>
        private readonly ScreenContext _context;

        /// <summary>正規の切り離し処理が始まっているか。</summary>
        private bool _detached;

        /// <summary>この表示が入力や表示状態を切り替える要素。</summary>
        public VisualElement Root { get; }

        /// <summary>未接続の要素を使って一つの画面を作り、親に追加する。</summary>
        /// <param name="context">表示中の履歴と依存先。</param>
        /// <param name="parent">画面を配置する親要素。</param>
        /// <param name="content">この表示専用に生成した要素。</param>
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

        /// <summary>UXML テンプレートを複製して表示ごとに独立した画面を作る。</summary>
        /// <param name="context">表示中の履歴と依存先。</param>
        /// <param name="parent">画面を配置する親要素。</param>
        /// <param name="template">複製するテンプレート。</param>
        public ToolkitScreen(ScreenContext context, VisualElement parent, VisualTreeAsset template)
            : this(context, parent, template ? template.CloneTree() : throw new ArgumentNullException(nameof(template))) { }

        /// <summary>ルートが外部からパネルを外された場合に限り、ホストへ依存先の消失を報告する。</summary>
        private void Lost(DetachFromPanelEvent evt)
        {
            if (!_detached && evt.target == Root) _context.ReportDependencyLost();
        }

        /// <summary>画面のルートで入力を有効または無効にする。</summary>
        /// <param name="enabled">入力を有効にする場合は true。</param>
        public override void SetInput(bool enabled)
        {
            if (!_detached) Root.SetEnabled(enabled);
        }

        /// <summary>ルートの表示とレイアウトへの参加を切り替える。</summary>
        /// <param name="visible">表示する場合は true。</param>
        public override void SetVisible(bool visible)
        {
            if (!_detached) Root.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>入力と切り離し通知を止めて、画面を親要素から外す。</summary>
        public override void Detach()
        {
            if (_detached) return;
            _detached = true;
            Root.UnregisterCallback<DetachFromPanelEvent>(Lost);
            Root.SetEnabled(false);
            Root.RemoveFromHierarchy();
        }
    }

    /// <summary>管理シーンの外にある常駐 UI に、起点への復旧を試せる画面を用意する。</summary>
    public sealed class NavigationRecovery : IDisposable
    {
        /// <summary>復旧画面の親要素。</summary>
        private readonly VisualElement _root;

        /// <summary>処理中の二重実行を防ぐ再試行ボタン。</summary>
        private readonly Button _reset;

        /// <summary>起点からの再開を要求する関数。</summary>
        private readonly Func<Task<NavigationResult>> _restart;

        /// <summary>直近の復旧結果を示す表示先。</summary>
        private readonly Label _message;

        /// <summary>復旧用の要素を非表示で常駐 UI に追加する。</summary>
        /// <param name="bootstrap">管理シーンを解放した後も残る親要素。</param>
        /// <param name="restart">再試行ボタンから呼び出す遷移処理。</param>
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

        /// <summary>復旧画面の表示状態を切り替える。</summary>
        /// <param name="visible">true なら最前面に表示する。</param>
        public void Show(bool visible)
        {
            _root.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            if (visible) _root.BringToFront();
        }

        /// <summary>再試行が完了するまで入力を止め、失敗時は結果を表示する。</summary>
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

        /// <summary>ボタンの購読を解除し、復旧用の要素を取り除く。</summary>
        public void Dispose()
        {
            _reset.clicked -= Retry;
            _root.RemoveFromHierarchy();
        }
    }
}
