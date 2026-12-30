using System;
using System.Threading;

namespace USceneGraph
{
    /// <summary>シーンを保持せず、公開物が使えるようになったときと失われたときだけ通知を受ける登録。</summary>
    internal abstract class SceneObserver : IDisposable, ISceneHandleOwner
    {
        /// <summary>監視の有効期間を定めるスコープ。</summary>
        internal readonly SceneScope Owner;

        /// <summary>監視する公開元のキー。</summary>
        internal readonly SceneKey Key;

        /// <summary>同じシーン内で監視する公開 ID。</summary>
        internal readonly string Id;

        /// <summary>監視者への新しい通知を止めたかを示すフラグ。</summary>
        private int _disposed;

        /// <summary>通知先となる所有者と監視対象を紐付ける。</summary>
        protected SceneObserver(SceneScope owner, SceneKey key, string id)
        {
            Owner = owner;
            Key = key;
            Id = id;
        }

        /// <summary>登録と所有者の両方が通知を受けられる状態か。</summary>
        public bool IsValid => Volatile.Read(ref _disposed) == 0 && Owner.IsOpen;

        /// <summary>監視対象に要求する型。</summary>
        internal abstract Type Contract { get; }

        /// <summary>対応する値が公開されたことを通知する。</summary>
        internal abstract void Available(SceneExport export);

        /// <summary>以前に通知した公開物が失われたことを通知する。</summary>
        internal abstract void Lost(SceneExport export);

        /// <summary>新しい通知を止め、通知済みのハンドルを無効にする。</summary>
        internal void Close() => Interlocked.Exchange(ref _disposed, 1);

        /// <summary>最初の解除要求だけをランタイムへ送る。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) Owner.Runtime.Unsubscribe(this);
        }
    }

    /// <summary>一つの契約型について公開と消失を対にして届ける監視者。</summary>
    internal sealed class SceneObserver<T> : SceneObserver where T : class
    {
        /// <summary>利用可能になったハンドルの通知先。</summary>
        private readonly Action<SceneHandle<T>> _available;

        /// <summary>直近の公開物が失効したときの通知先。</summary>
        private readonly Action _lost;

        /// <summary>公開済みの値。同じ値の重複通知と他の世代の消失通知を区別する。</summary>
        private SceneExport? _current;

        /// <summary>型付きの参照と開始、終了の通知先を受け取る。</summary>
        internal SceneObserver(SceneScope owner, SceneRef<T> reference, Action<SceneHandle<T>> available, Action lost)
            : base(owner, reference.Key, reference.ExportId)
        {
            _available = available;
            _lost = lost;
        }

        /// <summary>公開時に照合する監視対象の型。</summary>
        internal override Type Contract => typeof(T);

        /// <summary>通知時点で有効なハンドルだけを一度渡す。</summary>
        internal override void Available(SceneExport export)
        {
            if (!IsValid || _current != null || !(export is SceneExport<T> typed)) return;
            var handle = new SceneHandle<T>(typed, this);
            if (!handle.TryGet(out _)) return;
            _current = export;
            _available(handle);
        }

        /// <summary>通知済みの公開物と一致する場合だけ消失を通知する。</summary>
        internal override void Lost(SceneExport export)
        {
            if (!IsValid || export != _current) return;
            _current = null;
            _lost();
        }
    }

    public sealed partial class SceneRuntime
    {
        /// <summary>監視を所有者と対象に登録し、すでに利用できる値があれば通知を予約する。</summary>
        internal void Subscribe(SceneObserver observer)
        {
            if (!observer.Owner.IsOpen) throw new ObjectDisposedException(observer.Owner.Path);
            if (!_nodes.TryGetValue(observer.Key, out var node))
                throw new ArgumentException("Unknown scene " + observer.Key, nameof(observer));
            Post(() =>
            {
                if (!observer.IsValid) return;
                (node.Observers ??= new()).Add(observer);
                (observer.Owner.Observers ??= new()).Add(observer);
                if (node.Phase == ScenePhase.Active && node.Activation != null &&
                    node.Activation.Exports.TryGetValue(observer.Id, out var export))
                    Notify(observer, export, true);
            });
        }

        /// <summary>監視の取り外しをランタイムの変更キューに入れる。</summary>
        internal void Unsubscribe(SceneObserver observer) => Post(() => DetachObserver(observer));

        /// <summary>通知を停止し、所有者とシーンの両方から監視を取り除く。</summary>
        private void DetachObserver(SceneObserver observer)
        {
            observer.Close();
            observer.Owner.Observers?.Remove(observer);
            _nodes[observer.Key].Observers?.Remove(observer);
        }

        /// <summary>起動が確定した後に公開 ID の一致する監視者へ通知を予約する。</summary>
        private void Publish(Node node)
        {
            if (node.Observers == null) return;
            foreach (var observer in node.Observers)
                if (node.Activation!.Exports.TryGetValue(observer.Id, out var export))
                    Notify(observer, export, true);
        }

        /// <summary>一つの公開物を取り下げ、対応する監視者に知らせる。</summary>
        private void Withdraw(Node node, SceneExport export)
        {
            export.Clear();
            if (node.Observers == null) return;
            foreach (var observer in node.Observers)
                if (observer.Id == export.Id) Notify(observer, export, false);
        }

        /// <summary>通知をロック外で実行し、利用者の例外を他の通知から切り離す。</summary>
        private void Notify(SceneObserver observer, SceneExport export, bool available)
        {
            Defer(() =>
            {
                try
                {
                    if (available) observer.Available(export);
                    else observer.Lost(export);
                }
                catch (Exception error)
                {
                    Trace(SceneEventKind.CallbackFailed, export.Activation.InstanceId,
                        _nodes[observer.Key].Phase, error: error);
                }
            });
        }
    }
}
