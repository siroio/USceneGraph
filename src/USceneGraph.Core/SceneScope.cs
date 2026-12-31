using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph
{
    /// <summary>要求、取得、監視を所有する階層。閉じると子スコープもまとめて閉じる。</summary>
    public sealed partial class SceneScope : IAsyncDisposable
    {
        /// <summary>この所有範囲の要求と解放を直列化するランタイム。</summary>
        internal readonly SceneRuntime Runtime;

        /// <summary>所有範囲の終了開始を通知するキャンセル元。</summary>
        internal readonly CancellationTokenSource End = new();

        /// <summary>子の解放完了を伝える親スコープ。ルートでは未設定。</summary>
        internal readonly SceneScope? Parent;

        /// <summary>このスコープより先に閉じる子スコープ。</summary>
        internal HashSet<SceneScope>? Children;

        /// <summary>所有権を受け取り、まだ返却されていない取得の集合。</summary>
        internal HashSet<SceneLease>? Leases;

        /// <summary>子と自分の解放が終わるまで待機するための完了通知。</summary>
        internal readonly TaskCompletionSource<bool> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>取得の許可を待っている要求。閉じると成立前に取り消す。</summary>
        internal HashSet<SceneRuntime.Request>? Waiting;

        /// <summary>この範囲と子の後始末で発生した失敗の集計。</summary>
        internal List<SceneOperationException>? Failures;

        /// <summary>終了処理を開始し、新しい要求を受け付けない状態か。</summary>
        internal bool Closing;

        /// <summary>自分の要求を返却した結果、完了を待っている後始末の件数。</summary>
        internal int Returning;

        /// <summary>子の終了後に自分の取得の返却を開始したか。</summary>
        internal bool Releasing;

        /// <summary>親への完了通知を含む終了処理が済んだか。</summary>
        internal bool Closed;

        /// <summary>ランタイムの処理待ちでも、利用者から即時に確認できる終了フラグ。</summary>
        private int _closed;

        /// <summary>親があればパスを継承し、同名の所有者を区別する ID を設定する。</summary>
        internal SceneScope(SceneRuntime runtime, SceneScope? parent, string name, long id)
        {
            Runtime = runtime;
            Lifetime = End.Token;
            Parent = parent;
            Path = parent == null ? name : parent.Path + "/" + name;
            ScopeId = id;
        }

        /// <summary>終了開始時に取り消されるトークン。子の回収や物理アンロードの完了より先に通知される。</summary>
        public CancellationToken Lifetime { get; }

        /// <summary>ルートからの名前をスラッシュで連結した診断用のパス。</summary>
        public string Path { get; }

        /// <summary>同じ名前のスコープ同士も区別できるランタイム内の番号。</summary>
        public long ScopeId { get; }

        /// <summary>このスコープが所属するランタイム。</summary>
        public Guid RuntimeId => Runtime.RuntimeId;

        /// <summary>自身とすべての祖先が新しい要求を受け付けられる状態かどうか。</summary>
        public bool IsOpen
        {
            get
            {
                for (SceneScope? owner = this; owner != null; owner = owner.Parent)
                    if (Volatile.Read(ref owner._closed) != 0) return false;
                return true;
            }
        }

        /// <summary>親より先に個別に閉じることもできる子スコープを作る。</summary>
        /// <param name="name">空白だけの名前やスラッシュを含む名前は指定できない。</param>
        /// <returns>親を閉じると一緒に閉じる新しいスコープ。</returns>
        /// <exception cref="ObjectDisposedException">親が閉じている場合。</exception>
        public SceneScope CreateChild(string name) => Runtime.CreateChild(this, name);

        /// <summary>シーンと必須依存を起動し、コンテンツを利用できるまで待つ。</summary>
        /// <param name="key">カタログに登録したシーンキー。</param>
        /// <param name="reason">Scene Graph に表示する用途。省略すると呼び出し元のメンバー名。</param>
        /// <param name="token">取得が成立するまでの待機だけを取り消す。</param>
        /// <returns>この所有者の利用権。返された ValueTask は一度だけ await する。</returns>
        public ValueTask<SceneLease> RunAsync(SceneKey key, [CallerMemberName] string reason = "",
            CancellationToken token = default) => Runtime.AcquireAsync(this, key, SceneMode.Run, reason, token);

        /// <summary>起動を要求せずにシーンを読み込んで保持する。ほかの利用者の Run は維持される。</summary>
        /// <param name="key">カタログに登録したシーンキー。</param>
        /// <param name="reason">Scene Graph に表示する用途。省略すると呼び出し元のメンバー名。</param>
        /// <param name="token">取得が成立するまでの待機だけを取り消す。</param>
        /// <returns>この所有者の保持権。返された ValueTask は一度だけ await する。</returns>
        public ValueTask<SceneLease> HoldAsync(SceneKey key, [CallerMemberName] string reason = "",
            CancellationToken token = default) => Runtime.AcquireAsync(this, key, SceneMode.Hold, reason, token);

        /// <summary>用途を記録してシーンを取得し、指定したモードが満たされるまで待つ。</summary>
        /// <param name="key">カタログに登録したシーンキー。</param>
        /// <param name="mode">ロードだけなら Hold、起動まで必要なら Run。</param>
        /// <param name="reason">診断画面に表示する保持理由。</param>
        /// <param name="token">この要求が成立するまでの待機を取り消す。</param>
        /// <returns>個別に返却できる取得。所有スコープを閉じると自動的に回収される。</returns>
        /// <exception cref="SceneUnavailableException">取得先または必須依存が隔離中の場合。</exception>
        /// <exception cref="InvalidOperationException">ライフサイクル処理からランタイムの完了を待とうとした場合。</exception>
        public Task<SceneLease> AcquireAsync(SceneKey key, SceneMode mode, string reason,
            CancellationToken token = default) => Runtime.AcquireAsync(this, key, mode, reason, token).AsTask();

        /// <summary>終了フラグを一度だけ設定し、新しい要求を受け付けない状態にする。</summary>
        internal bool Invalidate() => Interlocked.Exchange(ref _closed, 1) == 0;

        /// <summary>子スコープを閉じ、待機中の要求と成立済みの取得をまとめて回収する。</summary>
        /// <returns>配下の所有分を返却し、必要な後処理を待つタスク。</returns>
        /// <exception cref="SceneCleanupException">返却に伴う物理操作が失敗した場合。</exception>
        public ValueTask DisposeAsync()
        {
            Runtime.EnsureOutsideHook();
            if (Invalidate()) Runtime.Close(this);
            return new ValueTask(Completion.Task);
        }
    }
}
