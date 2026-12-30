using System;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph
{
    /// <summary>一つの所有者に付与した一回分の取得。返却しても他の所有者の取得は維持される。</summary>
    public sealed partial class SceneLease : IAsyncDisposable
    {
        /// <summary>寿命が最初に参照された時点で作る、この取得だけのキャンセル元。</summary>
        internal CancellationTokenSource? Source;

        /// <summary>キャンセル元の破棄後も同じトークンを返すために保持する。</summary>
        internal CancellationToken Token;

        /// <summary>失効を通知する段階に達したかどうか。トークンの初回取得と同じロックで更新する。</summary>
        internal bool LifetimeEnded;

        /// <summary>完了を待たずに済んだ共有返却に使う、成功済みの通知。</summary>
        private static readonly TaskCompletionSource<bool> Returned = CompletedReturn();

        /// <summary>同じ取得の返却で共有する通知。待機が必要なときに作る。</summary>
        private TaskCompletionSource<bool>? _completion;

        /// <summary>同期で完了した返却の結果を一度だけ作る。</summary>
        private static TaskCompletionSource<bool> CompletedReturn()
        {
            var result = new TaskCompletionSource<bool>();
            result.SetResult(true);
            return result;
        }

        /// <summary>後処理を待つ呼び出し元に同じ返却結果を返す。</summary>
        internal TaskCompletionSource<bool> Completion => LazyInitializer.EnsureInitialized(ref _completion,
            static () => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously))!;

        /// <summary>失効通知の後、返却を待機中の呼び出し元に完了を伝える。待機がなければ成功済みの通知を使う。</summary>
        internal void CompleteSharedReturn() =>
            Interlocked.CompareExchange(ref _completion, Returned, null)?.TrySetResult(true);

        /// <summary>返却開始と外部への失効通知が重複しないようにするフラグ。</summary>
        private int _returned;

        /// <summary>取得を要求した所有者と、許可時点の対象世代とモードを記録する。</summary>
        internal SceneLease(SceneScope owner, SceneInstanceId instanceId, long request, long lease,
            long activation, SceneMode mode, string reason)
        {
            Owner = owner;
            InstanceId = instanceId;
            RequestId = request;
            LeaseId = lease;
            ActivationId = activation;
            Mode = mode;
            Reason = reason;
        }

        /// <summary>この取得を管理するスコープ。</summary>
        public SceneScope Owner { get; }

        /// <summary>取得対象の物理シーンとロード世代。</summary>
        public SceneInstanceId InstanceId { get; }

        /// <summary>取得前の待機と、成立後の履歴を結び付ける要求番号。</summary>
        public long RequestId { get; }

        /// <summary>同じ所有者が同じシーンを複数回取得した場合も区別できる番号。</summary>
        public long LeaseId { get; }

        /// <summary>Run が使用する起動番号。起動を要求しない Hold は 0。</summary>
        public long ActivationId { get; }

        /// <summary>この取得で要求した Hold または Run。</summary>
        public SceneMode Mode { get; }

        /// <summary>取得時に利用者が指定した保持理由。</summary>
        public string Reason { get; }

        /// <summary>返却や外部消失で取得が失効したことを知らせるトークン。</summary>
        /// <remarks>初回参照時に作成する。返却後に初めて参照した場合も、この取得に固有の失効済みトークンを返す。</remarks>
        public CancellationToken Lifetime => Owner.Runtime.LeaseLifetime(this);

        /// <summary>障害によって失効した場合の原因と、この所有者からの依存経路。</summary>
        public SceneOperationException? Loss { get; internal set; }

        /// <summary>未返却で、所有スコープがまだ開いているかどうか。</summary>
        public bool IsValid => Volatile.Read(ref _returned) == 0 && Owner.IsOpen;

        /// <summary>この取得の無効化を最初に確定した呼び出しだけに true を返す。</summary>
        internal bool Invalidate() => Interlocked.Exchange(ref _returned, 1) == 0;

        /// <summary>この取得だけを返却し、必要になった停止や解放の完了を待つ。</summary>
        /// <returns>この返却によって必要になった後処理を待つタスク。他の所有者による保持は継続する。</returns>
        /// <remarks>同じ取得を再度返却しても、他の取得数は減らない。</remarks>
        public ValueTask DisposeAsync()
        {
            Owner.Runtime.EnsureOutsideHook();
            if (Invalidate()) Owner.Runtime.Release(this);
            return new ValueTask(Completion.Task);
        }
    }
}
