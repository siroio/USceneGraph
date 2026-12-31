using System;
using System.Collections;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Epic.OnlineServices;
using Epic.OnlineServices.Lobby;
using Epic.OnlineServices.Platform;
using NUnit.Framework;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.TestTools;
using USceneGraph.Fixtures;
using USceneGraph.Multiplayer;
using USceneGraph.Unity;

namespace USceneGraph.Tests
{
    /// <summary>ログインを行わず、EOS SDK が作る ID と実際の通知型でロビーの寿命を検証する。</summary>
    public sealed class EosLobbyTests
    {
        /// <summary>プラグインのライブラリを読み込み、EOS SDK の実際の ID を二つ作る。</summary>
        [UnityTest]
        public IEnumerator LobbyAndTransportSharePlayers()
        {
            Assert.That(Application.isBatchMode && TestDesktop.IsolatedRun());
            PlayEveryWare.EpicOnlineServices.EOSManager.EOSSingleton.LoadEOSLibraries();
            var options = new InitializeOptions { ProductName = "USceneGraph Tests", ProductVersion = "1" };
            var result = PlatformInterface.Initialize(ref options);
            Assert.That(result, Is.EqualTo(Result.Success).Or.EqualTo(Result.AlreadyConfigured));
            try
            {
                var local = ProductUserId.FromString("00000000000000000000000000000001");
                var remote = ProductUserId.FromString("00000000000000000000000000000002");
                Assert.That(local.IsValid() && remote.IsValid() && !local.Equals(remote));
                var test = VerifyAsync(local, remote);
                while (!test.IsCompleted) yield return null;
                test.GetAwaiter().GetResult();
            }
            finally
            {
                if (result == Result.Success) PlatformInterface.Shutdown();
            }
        }

        /// <summary>ロビー通知から所有権が増減することを実シーンで検証する。</summary>
        private static async Task VerifyAsync(ProductUserId local, ProductUserId remote)
        {
            await using var host = new UnitySceneHost(Paths.Catalog());
            await using var match = new SceneSession<ProductUserId>(host.Root);
            Assert.Throws<ArgumentNullException>(() => match.BindEosLobby(null, "test", local));
            Assert.Throws<ArgumentNullException>(() => match.BindEosLobby(null, "test", local, id => id));
            await using var lobby = new EosLobbyScenes<ProductUserId>(match, "test", local, id => id);
            var game = match.CreateSource<ulong>(id => id == 8 ? remote : local);
            void Notify(ProductUserId user, LobbyMemberStatus status, string room = "test")
            {
                var info = new LobbyMemberStatusReceivedCallbackInfo
                    { LobbyId = room, TargetUserId = user, CurrentStatus = status };
                lobby.OnMemberStatus(ref info);
            }

            Notify(remote, LobbyMemberStatus.Joined, "another");
            Assert.That(match.PlayerCount, Is.Zero);
            Notify(local, LobbyMemberStatus.Joined);
            Notify(remote, LobbyMemberStatus.Joined);
            Notify(ProductUserId.FromString("00000000000000000000000000000002"), LobbyMemberStatus.Joined);
            Assert.That(match.PlayerCount, Is.EqualTo(2));
            Assert.That(lobby.Members.Count, Is.EqualTo(2));
            Assert.That(lobby.Members.TryGet(remote, out var member));
            Assert.That(member.Scope, Is.SameAs(game.Join(8).Scope));
            var pin = await member.Scope.RunAsync("A");
            Notify(remote, LobbyMemberStatus.Promoted);
            Assert.That(member.IsConnected);
            Notify(remote, LobbyMemberStatus.Kicked);
            Assert.That(!member.IsConnected && pin.IsValid);
            await game.LeaveAsync(8);
            Assert.That(!pin.IsValid && host.Runtime.Explain("Terrain").Phase == ScenePhase.Absent);
            foreach (var status in new[] { LobbyMemberStatus.Left, LobbyMemberStatus.Disconnected })
            {
                Notify(remote, LobbyMemberStatus.Joined);
                Notify(remote, status);
                Assert.That(match.PlayerCount, Is.EqualTo(1));
            }
            Notify(remote, LobbyMemberStatus.Joined);
            Notify(local, LobbyMemberStatus.Left);
            await lobby.Members.WhenSettled;
            Assert.That(match.PlayerCount, Is.Zero);
            Notify(remote, LobbyMemberStatus.Joined);
            Assert.That(match.PlayerCount, Is.Zero);

            await using var other = new EosLobbyScenes<ProductUserId>(match, "new", local, id => id);
            other.Members.Join(local);
            other.Members.Join(remote);
            var closed = new LobbyMemberStatusReceivedCallbackInfo
                { LobbyId = "new", TargetUserId = remote, CurrentStatus = LobbyMemberStatus.Closed };
            other.OnMemberStatus(ref closed);
            await other.Members.WhenSettled;
            Assert.That(match.PlayerCount, Is.Zero);
            Debug.Log("USG-NET EOS native IDs, two sources, six member statuses, foreign lobby and local exit passed");
            await VerifyHostAsync(match, local);
        }

        /// <summary>接続済みのホストを後から登録し、NGO の停止後も EOS 側が所有権を保つことを確かめる。</summary>
        private static async Task VerifyHostAsync(SceneSession<ProductUserId> match, ProductUserId local)
        {
            await using var lobby = new EosLobbyScenes<ProductUserId>(match, "host", local, id => id);
            var member = lobby.Members.Join(local);
            var obj = new GameObject("Host", typeof(UnityTransport), typeof(NetworkManager));
            var manager = obj.GetComponent<NetworkManager>();
            try
            {
                ushort port;
                using (var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
                    port = (ushort)((IPEndPoint)socket.Client.LocalEndPoint).Port;
                var transport = obj.GetComponent<UnityTransport>();
                transport.SetConnectionData("127.0.0.1", port, "127.0.0.1");
                manager.NetworkConfig = new NetworkConfig { NetworkTransport = transport };
                Assert.Throws<InvalidOperationException>(() => match.BindNetcode(manager, _ => local));
                Assert.That(manager.StartHost());
                await using var server = match.BindNetcode(manager, _ => local);
                Assert.That(server.TryGet(manager.LocalClientId, out var player));
                Assert.That(player.Scope, Is.SameAs(member.Scope));
                var pin = await player.Scope.RunAsync("Audio");
                manager.Shutdown();
                double limit = Time.realtimeSinceStartupAsDouble + 10;
                while (manager.IsListening || manager.ShutdownInProgress)
                {
                    if (Time.realtimeSinceStartupAsDouble > limit) throw new TimeoutException("Shutdown");
                    await Awaitable.NextFrameAsync();
                }
                await server.WhenSettled;
                Assert.That(!player.IsConnected && member.IsConnected && pin.IsValid);
                Assert.That(match.PlayerCount, Is.EqualTo(1));
                await lobby.Members.LeaveAsync(local);
                Assert.That(!pin.IsValid && match.PlayerCount == 0);
                Debug.Log("USG-NET NGO host and EOS share ownership until the final departure");
            }
            finally
            {
                if (manager.IsListening) manager.Shutdown();
                UnityEngine.Object.Destroy(obj);
            }
        }
    }
}
