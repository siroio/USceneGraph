using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace USceneGraph.Multiplayer
{
    /// <summary>一つの SDK やロビーから受け取る参加・退出を、プレイヤーごとの所有権に変換する。</summary>
    /// <typeparam name="TConnection">この接続元で一意な接続 ID。</typeparam>
    /// <typeparam name="TPlayer">すべての接続元で共通のプレイヤー ID。</typeparam>
    public sealed class SceneConnections<TConnection, TPlayer> : IAsyncDisposable
        where TConnection : notnull where TPlayer : notnull
    {
        /// <summary>プレイヤーの所有範囲を共有する対戦。</summary>
        private readonly SceneSession<TPlayer> _session;

        /// <summary>参加時にだけ実行する ID の対応付け。</summary>
        private readonly Func<TConnection, TPlayer> _identify;

        /// <summary>SDK の購読を外す処理。</summary>
        private readonly Action? _detach;

        /// <summary>接続番号ごとに現在の一回の参加を保持する。</summary>
        private readonly Dictionary<TConnection, SceneConnection<TPlayer>> _links = new();

        /// <summary>購読解除の途中で再度終了を要求されても同じ完了を返す。</summary>
        private Task? _closing;

        /// <summary>イベント経由の退出と、同期コールバックで受け取った失敗。</summary>
        private Task _pending = Task.CompletedTask;

        /// <summary>この接続元が追跡している接続数。</summary>
        public int Count => _links.Count;

        /// <summary>取得した時点までの退出処理を待つタスク。同期コールバックからの解放失敗も通知する。</summary>
        public Task WhenSettled => _closing ?? _pending;

        /// <summary>対戦への登録は SceneSession.CreateSource に集約する。</summary>
        internal SceneConnections(SceneSession<TPlayer> session, Func<TConnection, TPlayer> identify, Action? detach)
        {
            _session = session;
            _identify = identify ?? throw new ArgumentNullException(nameof(identify));
            _detach = detach;
        }

        /// <summary>初回参加と途中参加に同じ経路を使う。参加中の重複通知では何も追加しない。</summary>
        /// <param name="id">この接続元で発行された ID。</param>
        /// <returns>退出時まで有効な接続。非同期の準備開始前に保存しておく。</returns>
        public SceneConnection<TPlayer> Join(TConnection id)
        {
            if (_closing != null || !_session.IsOpen) throw new ObjectDisposedException(nameof(SceneConnections<TConnection, TPlayer>));
            if (_links.TryGetValue(id, out var current)) return current;
            var player = _identify(id);
            if (_closing != null) throw new ObjectDisposedException(nameof(SceneConnections<TConnection, TPlayer>));
            if (_links.TryGetValue(id, out current)) return current;
            var link = _session.Connect(player);
            _links.Add(id, link);
            return link;
        }

        /// <summary>SDK の同期コールバックから参加を通知する。登録失敗は WhenSettled から取得できる。</summary>
        /// <param name="id">接続元で確認した ID。終了後の遅延通知は無視する。</param>
        public void NotifyJoined(TConnection id)
        {
            if (_closing != null || !_session.IsOpen) return;
            try { Join(id); }
            catch (Exception error) { Track(Task.FromException(error)); }
        }

        /// <summary>現在の接続を取得する。未参加の ID からは新しい所有者を作らない。</summary>
        /// <param name="id">通信層が確定した送信者 ID。</param>
        /// <param name="connection">見つかった接続。存在しない場合は null。</param>
        /// <returns>現在有効な接続がある場合は true。</returns>
        public bool TryGet(TConnection id, out SceneConnection<TPlayer> connection)
        {
            if (_closing == null && _links.TryGetValue(id, out connection!) && connection.IsConnected) return true;
            connection = null!;
            return false;
        }

        /// <summary>一回の参加を終了する。切断通知が重複しても他の接続には影響しない。</summary>
        /// <param name="id">退出した接続 ID。</param>
        /// <param name="expected">遅れて届く処理では参加時の接続を指定して、番号が再利用された場合の誤解放を防ぐ。</param>
        /// <returns>今回の退出に伴うシーンの返却完了を待つタスク。</returns>
        public Task LeaveAsync(TConnection id, SceneConnection<TPlayer>? expected = null)
        {
            if (_closing != null || !_links.TryGetValue(id, out var link) || (expected != null && expected != link))
                return Task.CompletedTask;
            _session.Scope.Runtime.EnsureOutsideHook();
            _links.Remove(id);
            return Release(link);
        }

        /// <summary>解放通知が再度終了を要求しても待てるよう、スコープを閉じる前に完了タスクを登録する。</summary>
        private Task Release(SceneConnection<TPlayer> link)
        {
            link.Left = true;
            var scope = _session.Disconnect(link.PlayerId, link.Owner, link.ReadyRound);
            if (scope == null) return Task.CompletedTask;
            Track(scope.Completion.Task);
            return scope.DisposeAsync().AsTask();
        }

        /// <summary>未完了の処理と後から監視する必要がある失敗だけを保持する。</summary>
        private void Track(Task task)
        {
            if (!task.IsCompletedSuccessfully)
                _pending = _pending.IsCompletedSuccessfully ? task : Task.WhenAll(_pending, task);
        }

        /// <summary>購読を解除し、この接続元に残った参加者全員を退出させる。</summary>
        /// <returns>すでに始まっている解放も含めた終了タスク。</returns>
        public ValueTask DisposeAsync()
        {
            _session.Scope.Runtime.EnsureOutsideHook();
            if (_closing != null) return new ValueTask(_closing);
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _closing = done.Task;
            _session.Detach(this);
            try { _detach?.Invoke(); }
            catch (Exception error) { Track(Task.FromException(error)); }
            foreach (var link in _links.Values) Release(link);
            _links.Clear();
            _ = SceneSession<TPlayer>.FinishAsync(_pending, done);
            return new ValueTask(_closing);
        }
    }
}
