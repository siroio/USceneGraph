using System;
using Epic.OnlineServices;
using Epic.OnlineServices.Lobby;

namespace USceneGraph.Multiplayer
{
    /// <summary>参加済みの EOS ロビーを対戦に結び付ける。</summary>
    public static class EosScenes
    {
        /// <summary>製品ユーザー ID を対戦のプレイヤー ID として使う。</summary>
        /// <param name="session">NGO などの接続元も登録できる対戦。</param>
        /// <param name="lobby">初期化済みの EOS ロビーインターフェイス。</param>
        /// <param name="lobbyId">参加しているロビーの ID。</param>
        /// <param name="localUser">ロビーに参加したローカルユーザー。</param>
        /// <returns>既存の参加者と、今後参加するメンバーを追跡する接続元。</returns>
        public static SceneConnections<ProductUserId, ProductUserId> BindEosLobby(
            this SceneSession<ProductUserId> session, LobbyInterface lobby, string lobbyId, ProductUserId localUser) =>
            session.BindEosLobby(lobby, lobbyId, localUser, id => id);

        /// <summary>ロビーの現在のメンバーと以後の在籍通知を、共通のプレイヤー ID に変換して登録する。</summary>
        /// <typeparam name="TPlayer">ゲーム内で一意なプレイヤー ID。</typeparam>
        /// <param name="session">他の接続元と共有する対戦。</param>
        /// <param name="lobby">初期化済みの EOS ロビーインターフェイス。</param>
        /// <param name="lobbyId">参加しているロビーの ID。</param>
        /// <param name="localUser">ロビーに参加したローカルユーザー。</param>
        /// <param name="identify">製品ユーザー ID からゲーム側の ID を解決する関数。</param>
        /// <returns>EOS の終了より前に破棄する接続元。破棄すると通知の購読も解除する。</returns>
        public static SceneConnections<ProductUserId, TPlayer> BindEosLobby<TPlayer>(this SceneSession<TPlayer> session,
            LobbyInterface lobby, string lobbyId, ProductUserId localUser, Func<ProductUserId, TPlayer> identify)
            where TPlayer : notnull
        {
            if (lobby == null) throw new ArgumentNullException(nameof(lobby));
            var source = new EosLobbyScenes<TPlayer>(session, lobbyId, localUser, identify);
            source.Subscribe(lobby);
            return source.Members;
        }
    }
}
