using System;
using System.Threading;
using global::VContainer;

namespace USceneGraph.Navigation
{
    /// <summary>直近の親セッションの VContainer スコープの下に子スコープを作る。ルートの寿命は呼び出し元が管理する。</summary>
    public sealed class NavigationContainer : NavigationNode
    {
        /// <summary>親ノードにコンテナーがないときの親。</summary>
        private readonly IObjectResolver _root;

        /// <summary>子スコープに固有の依存を登録する処理。</summary>
        private readonly Action<IContainerBuilder, NodeContext>? _install;

        /// <summary>このノード自身が所有する子スコープ。</summary>
        private IScopedObjectResolver? _scope;

        /// <summary>Standby から Release まで利用できる依存解決の窓口。</summary>
        public IObjectResolver Resolver => _scope ?? throw new InvalidOperationException("No active container scope.");

        /// <summary>親に使うコンテナーと、このノード固有の登録手順を指定する。</summary>
        /// <param name="root">親ノードにスコープがない場合に使うコンテナー。</param>
        /// <param name="install">コンテキストの登録に続いて行う追加の登録処理。</param>
        public NavigationContainer(IObjectResolver root, Action<IContainerBuilder, NodeContext>? install = null)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            _install = install;
        }

        /// <summary>子スコープを一つ作り、対象の NodeContext を登録する。</summary>
        /// <param name="context">開始するノードの情報。</param>
        /// <param name="token">ノードの有効期間。</param>
        public override void Standby(NodeContext context, CancellationToken token)
        {
            if (_scope != null) throw new InvalidOperationException("Return a new NavigationContainer per node.");
            token.ThrowIfCancellationRequested();
            var parent = Nearest(context.Parent)?.Resolver ?? _root;
            _scope = parent.CreateScope(builder =>
            {
                builder.RegisterInstance(context);
                _install?.Invoke(builder, context);
            });
        }

        /// <summary>指定したノード自身から親へたどり、最初のコンテナーを取得する。</summary>
        private static NavigationContainer? Nearest(NodeContext? context)
        {
            for (var current = context; current != null; current = current.Parent)
                if (current.Node is NavigationContainer scope) return scope;
            return null;
        }

        /// <summary>画面自身から親セッションへ順にスコープを探す。</summary>
        /// <param name="context">解決元の画面。</param>
        /// <returns>最も近いコンテナーの解決窓口。</returns>
        /// <exception cref="InvalidOperationException">利用可能なコンテナーがない場合。</exception>
        public static IObjectResolver For(ScreenContext context) =>
            Nearest(context.Node)?.Resolver ?? throw new InvalidOperationException("No navigation scope for this view.");

        /// <summary>このノードが作成した子スコープを破棄する。</summary>
        public override void Release()
        {
            var scope = _scope;
            _scope = null;
            scope?.Dispose();
        }
    }
}
