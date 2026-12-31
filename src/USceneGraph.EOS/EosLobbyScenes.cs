using System;
using System.Threading.Tasks;
using Epic.OnlineServices;
using Epic.OnlineServices.Lobby;

namespace USceneGraph.Multiplayer
{
    /// <summary>一つの EOS ロビーの在籍をプレイヤーの所有権に反映する。EOS の初期化やログインはゲーム側が行う。</summary>
    /// <typeparam name="TPlayer">ネットワーク接続や他のサービスとも共有する、認証済みのプレイヤー ID。</typeparam>
    public sealed class EosLobbyScenes<TPlayer> : IAsyncDisposable where TPlayer : notnull
    {
        /// <summary>別のロビー宛ての通知を除外するためのロビー ID。</summary>
        private readonly string _lobbyId;

        /// <summary>このロビーに参加中のローカルユーザー。</summary>
        private readonly ProductUserId _localUser;

        /// <summary>購読を開始した EOS インターフェイス。</summary>
        private LobbyInterface _lobby;

        /// <summary>自分で開始した購読だけを解除するための番号。</summary>
        private ulong _notification;

        /// <summary>自身の退出後や終了後に到着する通知を無視する。</summary>
        private bool _closed;

        /// <summary>このロビーの参加者。既存の EOS 管理コードから初期メンバーを Join で渡すこともできる。</summary>
        public SceneConnections<ProductUserId, TPlayer> Members { get; }

        /// <summary>参加済みのロビーに対応する接続元を作る。通知を直接渡すか、Subscribe を一度だけ呼び出す。</summary>
        /// <param name="session">他の接続元と共有する対戦。</param>
        /// <param name="lobbyId">EOS が発行したロビー ID。</param>
        /// <param name="localUser">ローカルの製品ユーザー ID。</param>
        /// <param name="identify">製品ユーザー ID からゲーム側の ID を解決する関数。</param>
        public EosLobbyScenes(SceneSession<TPlayer> session, string lobbyId, ProductUserId localUser,
            Func<ProductUserId, TPlayer> identify)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (string.IsNullOrWhiteSpace(lobbyId)) throw new ArgumentException("Missing lobby ID.", nameof(lobbyId));
            _localUser = localUser ?? throw new ArgumentNullException(nameof(localUser));
            _lobbyId = lobbyId;
            Members = session.CreateSource(identify, Detach);
        }

        /// <summary>ロビーの変更通知を購読し、参加済みのメンバーも EOS の現在の一覧から登録する。</summary>
        /// <param name="lobby">参加したプラットフォームのロビーインターフェイス。</param>
        /// <remarks>ゲームがすでに購読している場合は、このメソッドを使わず OnMemberStatus に通知を渡す。</remarks>
        public void Subscribe(LobbyInterface lobby)
        {
            if (_closed) throw new ObjectDisposedException(nameof(EosLobbyScenes<TPlayer>));
            if (_lobby != null) throw new InvalidOperationException("Already subscribed to this lobby.");
            _lobby = lobby ?? throw new ArgumentNullException(nameof(lobby));
            try
            {
                var options = new AddNotifyLobbyMemberStatusReceivedOptions();
                _notification = lobby.AddNotifyLobbyMemberStatusReceived(ref options, null, OnMemberStatus);
                if (_notification == 0) throw new InvalidOperationException("Cannot subscribe to lobby membership.");
                var query = new CopyLobbyDetailsHandleOptions { LobbyId = _lobbyId, LocalUserId = _localUser };
                var result = lobby.CopyLobbyDetailsHandle(ref query, out var details);
                if (result != Result.Success) throw new InvalidOperationException("Cannot read lobby members: " + result);
                try
                {
                    var countOptions = new LobbyDetailsGetMemberCountOptions();
                    uint count = details.GetMemberCount(ref countOptions);
                    for (uint i = 0; i < count; ++i)
                    {
                        var item = new LobbyDetailsGetMemberByIndexOptions { MemberIndex = i };
                        var id = details.GetMemberByIndex(ref item);
                        if (id != null) Members.Join(id);
                    }
                }
                finally { details.Release(); }
            }
            catch
            {
                _ = Members.DisposeAsync();
                throw;
            }
        }

        /// <summary>EOS のメンバー変更通知を受け取る。昇格は在籍に影響しない。自身の退出とロビー閉鎖では全員を外す。</summary>
        /// <param name="data">EOS から渡された通知。コールバック終了後に通知構造体は保持しない。</param>
        public void OnMemberStatus(ref LobbyMemberStatusReceivedCallbackInfo data)
        {
            if (_closed || !string.Equals(_lobbyId, data.LobbyId, StringComparison.Ordinal)) return;
            var id = data.TargetUserId;
            switch (data.CurrentStatus)
            {
                case LobbyMemberStatus.Joined:
                    if (id != null) Members.NotifyJoined(id);
                    break;
                case LobbyMemberStatus.Left:
                case LobbyMemberStatus.Disconnected:
                case LobbyMemberStatus.Kicked:
                    if (_localUser.Equals(id)) _ = Members.DisposeAsync();
                    else if (id != null) _ = Members.LeaveAsync(id);
                    break;
                case LobbyMemberStatus.Closed:
                    _ = Members.DisposeAsync();
                    break;
            }
        }

        /// <summary>このアダプターが登録した通知だけを外す。</summary>
        private void Detach()
        {
            _closed = true;
            if (_notification != 0) _lobby.RemoveNotifyLobbyMemberStatusReceived(_notification);
            _lobby = null;
        }

        /// <summary>EOS プラットフォームを終了する前に呼び出す。ロビー自体からの退出はゲーム側で行う。</summary>
        /// <returns>購読解除とロビー由来の所有権の返却を待つタスク。</returns>
        public ValueTask DisposeAsync() => Members.DisposeAsync();
    }
}
