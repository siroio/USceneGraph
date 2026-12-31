using System;
using System.Collections.Generic;
using System.IO;
using Unity.Netcode;
using UnityEngine.SceneManagement;

namespace USceneGraph.Multiplayer
{
    /// <summary>Netcode for GameObjects のサーバーとホストから接続とローカルシーンの境界を設定する。</summary>
    public static class NetcodeScenes
    {
        /// <summary>接続番号をそのままプレイヤー ID として使う対戦を接続する。</summary>
        /// <param name="session">このサーバーの一回の起動に対応する対戦。</param>
        /// <param name="manager">起動済みのサーバーまたはホスト。</param>
        /// <returns>準備報告を送信者から照合するための接続元。</returns>
        public static SceneConnections<ulong, ulong> BindNetcode(this SceneSession<ulong> session,
            NetworkManager manager) => session.BindNetcode(manager, id => id);

        /// <summary>現在の参加者を取り込み、以降の参加、切断、サーバー停止を追跡する。</summary>
        /// <typeparam name="TPlayer">ゲーム内で一意なプレイヤー ID。</typeparam>
        /// <param name="session">EOS などの接続元とも共有できる対戦。</param>
        /// <param name="manager">起動済みのサーバーまたはホスト。分散権限モードは対象外。</param>
        /// <param name="identify">検証済みの接続番号からプレイヤー ID を引く関数。</param>
        /// <returns>プレイヤーごとの所有範囲と、切断時の返却完了を取得できる接続元。</returns>
        public static SceneConnections<ulong, TPlayer> BindNetcode<TPlayer>(this SceneSession<TPlayer> session,
            NetworkManager manager, Func<ulong, TPlayer> identify) where TPlayer : notnull
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (!manager) throw new ArgumentNullException(nameof(manager));
            if (!manager.IsListening || !manager.IsServer || manager.DistributedAuthorityMode)
                throw new InvalidOperationException("Bind after starting a client-server host or server.");

            SceneConnections<ulong, TPlayer> source = null;
            source = session.CreateSource(identify, Detach);
            try
            {
                manager.OnConnectionEvent += OnConnection;
                manager.OnServerStopped += OnStopped;
                foreach (var id in manager.ConnectedClientsIds) source.Join(id);
                return source;
            }
            catch
            {
                _ = source.DisposeAsync();
                throw;
            }

            void OnConnection(NetworkManager sender, ConnectionEventData data)
            {
                if (data.EventType == ConnectionEvent.ClientConnected) source.NotifyJoined(data.ClientId);
                else if (data.EventType == ConnectionEvent.ClientDisconnected) _ = source.LeaveAsync(data.ClientId);
            }

            void OnStopped(bool wasHost) => _ = source.DisposeAsync();

            void Detach()
            {
                if (!manager) return;
                manager.OnConnectionEvent -= OnConnection;
                manager.OnServerStopped -= OnStopped;
            }
        }

        /// <summary>途中参加者へのシーン同期から、USceneGraph が端末ごとにロードするシーンを除く。</summary>
        /// <param name="manager">統合シーン管理を有効にしたサーバー側のシーンマネージャー。</param>
        /// <param name="catalog">ローカル専用シーンのカタログ。ネットワーク同期対象を含めない。</param>
        /// <returns>既存の検証処理も尊重するフィルター。不要になった時点で Dispose する。</returns>
        /// <remarks>ビルドにないシーンは名前で照合する。同期シーンと名前が重なる場合は独自の検証処理を使う。</remarks>
        public static IDisposable ExcludeLocalScenes(this NetworkSceneManager manager, SceneCatalog catalog)
        {
            if (manager == null) throw new ArgumentNullException(nameof(manager));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            return new LocalSceneFilter(manager, catalog);
        }

        /// <summary>NGO の検証デリゲートに先行する条件を残し、登録順と異なる順序でも解除できるようにする。</summary>
        private sealed class LocalSceneFilter : IDisposable
        {
            /// <summary>このフィルターを取り付けたマネージャー。</summary>
            private readonly NetworkSceneManager _manager;

            /// <summary>ビルドに含まれる同名シーンを区別するためのインデックス。</summary>
            private readonly HashSet<int> _indices = new();

            /// <summary>負のビルド番号しか持たないシーンの名前。</summary>
            private readonly HashSet<string> _names = new(StringComparer.Ordinal);

            /// <summary>登録直前の検証処理。</summary>
            private readonly NetworkSceneManager.VerifySceneBeforeLoadingDelegateHandler _previous;

            /// <summary>後続のフィルターが残っていても自分の条件を無効にする。</summary>
            private bool _disposed;

            /// <summary>登録時にシーンの識別情報を一度だけ解決する。</summary>
            internal LocalSceneFilter(NetworkSceneManager manager, SceneCatalog catalog)
            {
                foreach (var key in catalog.LoadOrder)
                {
                    string path = catalog[key].AssetId;
                    int index = SceneUtility.GetBuildIndexByScenePath(path);
                    if (index >= 0) _indices.Add(index);
                    else _names.Add(Path.GetFileNameWithoutExtension(path));
                }
                _manager = manager;
                _previous = manager.VerifySceneBeforeLoading;
                manager.VerifySceneBeforeLoading = Validate;
            }

            /// <summary>既存の条件とローカル専用の条件をともに満たすときだけ同期を許可する。</summary>
            private bool Validate(int index, string name, LoadSceneMode mode)
            {
                if (_previous != null && !_previous(index, name, mode)) return false;
                return _disposed || !(index >= 0 ? _indices.Contains(index) : _names.Contains(name));
            }

            /// <summary>後からゲーム側が置き換えたデリゲートは変更しない。</summary>
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                if (_manager.VerifySceneBeforeLoading != Validate) return;
                var restore = _previous;
                while (restore?.Target is LocalSceneFilter filter && filter._disposed)
                    restore = filter._previous;
                _manager.VerifySceneBeforeLoading = restore;
            }
        }
    }
}
