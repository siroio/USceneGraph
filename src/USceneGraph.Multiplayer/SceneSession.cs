using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace USceneGraph.Multiplayer
{
    /// <summary>複数の接続元をゲームのプレイヤー ID に集約し、シーンの寿命とラウンドの開始条件を管理する。</summary>
    /// <typeparam name="TPlayer">ゲームが認証済みの対応表から決める、セッション内で一意な ID。</typeparam>
    /// <remarks>参加、退出、準備完了はゲームの同じスレッドで処理する。Unity ではメインスレッドを使う。</remarks>
    public sealed class SceneSession<TPlayer> : IAsyncDisposable where TPlayer : notnull
    {
        /// <summary>プレイヤーが使う一つのスコープと、参加中の接続数。</summary>
        internal sealed class Player
        {
            /// <summary>接続元が違っても同じプレイヤーなら共有する所有範囲。</summary>
            internal readonly SceneScope Scope;

            /// <summary>まだ退出していない接続数。</summary>
            internal int Connections;

            /// <summary>このラウンドの準備完了を報告した有効な接続数。</summary>
            internal int Ready;

            /// <summary>初回の参加時に作った所有範囲を受け取る。</summary>
            internal Player(SceneScope scope) => Scope = scope;
        }

        /// <summary>現在の参加者。外部 ID はスコープの表示名に含めない。</summary>
        private readonly Dictionary<TPlayer, Player> _players = new();

        /// <summary>セッション終了時に購読を外す接続元。</summary>
        private readonly HashSet<IAsyncDisposable> _sources = new();

        /// <summary>同じ ID で参加し直した場合も区別できる表示番号。</summary>
        private long _nextNumber;

        /// <summary>終了を要求したすべての呼び出しに返すタスク。</summary>
        private Task? _closing;

        /// <summary>対戦全体で使う所有範囲。セッションを閉じると子の取得も返る。</summary>
        public SceneScope Scope { get; }

        /// <summary>同じプレイヤーの複数の接続を一人にまとめた人数。</summary>
        public int PlayerCount => _players.Count;

        /// <summary>現在のラウンドで準備完了を報告している人数。</summary>
        public int ReadyCount { get; private set; }

        /// <summary>受け付けるラウンド番号。開始前は 0。</summary>
        public ulong Round { get; private set; }

        /// <summary>現在の参加者が一人以上いて、全員が同じラウンドの準備を終えているか。</summary>
        public bool AllReady => IsOpen && PlayerCount > 0 && ReadyCount == PlayerCount;

        /// <summary>このラウンドで開始を許可したか。途中参加や退出で取り消されない。</summary>
        public bool Started { get; private set; }

        /// <summary>新しい参加やラウンド変更を受け付けられるか。</summary>
        internal bool IsOpen => _closing == null && Scope.IsOpen;

        /// <summary>指定した親の下に一つの対戦を作る。</summary>
        /// <param name="parent">ゲームや通信セッションの所有範囲。</param>
        /// <param name="name">Scene Graph で区別する対戦名。</param>
        public SceneSession(SceneScope parent, string name = "Match")
        {
            Scope = (parent ?? throw new ArgumentNullException(nameof(parent))).CreateChild(name);
            Scope.Lifetime.Register(static state => _ = ((SceneSession<TPlayer>)state!).DisposeAsync(), this);
        }

        /// <summary>接続元ごとに独立した参加・退出の受付を作る。</summary>
        /// <typeparam name="TConnection">接続元が割り当てた接続番号やユーザー ID。</typeparam>
        /// <param name="identify">確認済みの接続 ID をゲーム側のプレイヤー ID に変換する関数。</param>
        /// <param name="detach">接続元または対戦の終了時に、一度だけ購読を外す処理。</param>
        /// <returns>同じ接続 ID の重複通知をまとめる接続元。</returns>
        public SceneConnections<TConnection, TPlayer> CreateSource<TConnection>(
            Func<TConnection, TPlayer> identify, Action? detach = null) where TConnection : notnull
        {
            EnsureOpen();
            var source = new SceneConnections<TConnection, TPlayer>(this, identify, detach);
            _sources.Add(source);
            return source;
        }

        /// <summary>新しいラウンドの準備を開始し、前回の報告をすべて無効にする。</summary>
        /// <param name="round">サーバーが割り当てた、前回より大きい正の番号。</param>
        public void BeginRound(ulong round)
        {
            EnsureOpen();
            if (round <= Round) throw new ArgumentOutOfRangeException(nameof(round));
            Round = round;
            Started = false;
            ReadyCount = 0;
            foreach (var player in _players.Values) player.Ready = 0;
        }

        /// <summary>指定したラウンドの開始を一度だけ許可する。通信やゲームの開始は呼び出し側で行う。</summary>
        /// <param name="round">開始するラウンド番号。</param>
        /// <param name="minimumPlayers">途中退出があっても必要な最低人数。</param>
        /// <returns>全員の準備が済み、今回の呼び出しで開始が決まった場合は true。</returns>
        public bool TryStart(ulong round, int minimumPlayers = 1)
        {
            if (minimumPlayers < 1) throw new ArgumentOutOfRangeException(nameof(minimumPlayers));
            if (Started || round != Round || !AllReady || PlayerCount < minimumPlayers) return false;
            Started = true;
            return true;
        }

        /// <summary>認証済みのプレイヤーを探し、最初の接続だけがスコープを作る。</summary>
        internal SceneConnection<TPlayer> Connect(TPlayer id)
        {
            EnsureOpen();
            if (!_players.TryGetValue(id, out var player))
            {
                player = new Player(Scope.CreateChild("Player-" + ++_nextNumber));
                _players.Add(id, player);
            }
            player.Connections++;
            return new SceneConnection<TPlayer>(this, id, player);
        }

        /// <summary>その人の最初の準備完了だけを人数に加える。</summary>
        internal void MarkReady(Player player)
        {
            player.Ready++;
            if (player.Ready == 1) ReadyCount++;
        }

        /// <summary>退出者の準備報告を取り消す。最後の接続だけが返却すべきスコープを受け取る。</summary>
        internal SceneScope? Disconnect(TPlayer id, Player player, ulong readyRound)
        {
            if (Round != 0 && readyRound == Round)
            {
                player.Ready--;
                if (player.Ready == 0) ReadyCount--;
            }
            player.Connections--;
            if (player.Connections != 0) return null;
            _players.Remove(id);
            return player.Scope;
        }

        /// <summary>明示的に終了した接続元の登録を外す。</summary>
        internal void Detach(IAsyncDisposable source) => _sources.Remove(source);

        /// <summary>終了中の対戦への参加やラウンド再開を拒否する。</summary>
        private void EnsureOpen()
        {
            if (!IsOpen) throw new ObjectDisposedException(nameof(SceneSession<TPlayer>));
        }

        /// <summary>すべての接続元の購読を外し、対戦に属するシーンの返却完了を待つ。</summary>
        /// <returns>親の所有範囲を維持したまま、この対戦の終了を待つタスク。</returns>
        public ValueTask DisposeAsync()
        {
            Scope.Runtime.EnsureOutsideHook();
            if (_closing != null) return new ValueTask(_closing);
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _closing = done.Task;
            var pending = new List<Task>(_sources.Count + 1);
            foreach (var source in new List<IAsyncDisposable>(_sources))
                pending.Add(source.DisposeAsync().AsTask());
            pending.Add(Scope.DisposeAsync().AsTask());
            _ = FinishAsync(Task.WhenAll(pending), done);
            return new ValueTask(_closing);
        }

        /// <summary>一つの接続元の後処理が失敗しても、残りの返却をすべて待つ。</summary>
        internal static async Task FinishAsync(Task pending, TaskCompletionSource<bool> done)
        {
            try
            {
                await pending.ConfigureAwait(false);
                done.TrySetResult(true);
            }
            catch (Exception error) { done.TrySetException(error); }
        }
    }
}
