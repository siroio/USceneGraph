using System;
using System.Threading.Tasks;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Networking.Transport;
using UnityEngine;
using UnityEngine.SceneManagement;
using USceneGraph;
using USceneGraph.Fixtures;
using USceneGraph.Multiplayer;
using USceneGraph.Unity;

/// <summary>隔離した Windows Player で、専用サーバーと二人の参加者を動かす結合試験。</summary>
public static class NetworkMatch
{
    /// <summary>最初の参加者を待つ段階。</summary>
    private const int Waiting = 1;

    /// <summary>最初のラウンドが始まっており、途中参加者に現状を送れる段階。</summary>
    internal const int InProgress = 2;

    /// <summary>この入力例で攻撃が当たる tick。相手の防御で勝敗が変わる。</summary>
    internal const int StrikeTick = 200;

    /// <summary>次のラウンドに全員で移動する段階。</summary>
    private const int NextRound = 3;

    /// <summary>最初の参加者が先に切断する段階。</summary>
    private const int FirstExit = 4;

    /// <summary>残りの参加者も切断する段階。</summary>
    private const int LastExit = 5;

    /// <summary>明示的に指定された検証用バッチ起動でだけ実行する。</summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static async void Launch()
    {
        var args = Environment.GetCommandLineArgs();
        var flag = Array.IndexOf(args, "-usgRole");
        if (flag < 0) return;
        try
        {
            Check(Application.isBatchMode && TestDesktop.IsolatedRun() && Application.runInBackground, "desktop");
            string role = args[flag + 1];
            ushort port = ushort.Parse(args[flag + 2]);
            uint delay = uint.Parse(args[Array.IndexOf(args, "-usgDelay") + 1]);
            await RunAsync(role, port, delay);
            Debug.Log($"USG-NET PASS role={role} delay={delay}");
            Application.Quit(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            Application.Quit(1);
        }
    }

    /// <summary>統合シーン管理を有効にしたまま Unity Transport でループバック通信する。</summary>
    private static async Task RunAsync(string role, ushort port, uint delay)
    {
        bool server = role == "server";
        var obj = new GameObject("Network", typeof(UnityTransport), typeof(NetworkManager));
        var transport = obj.GetComponent<UnityTransport>();
        var manager = obj.GetComponent<NetworkManager>();
        transport.SetConnectionData("127.0.0.1", port, "127.0.0.1");
        transport.HeartbeatTimeoutMS = 500;
        transport.DisconnectTimeoutMS = 6000;
        manager.NetworkConfig = new NetworkConfig { NetworkTransport = transport, EnableSceneManagement = true };
        var prefab = Resources.Load<GameObject>("Link");
        manager.AddNetworkPrefab(prefab);
        Check(server ? manager.StartServer() : manager.StartClient(), "start " + role);
        Debug.Log($"USG-NET role={role} port={port}");
        if (delay != 0)
        {
            transport.GetNetworkDriver().ModifyNetworkSimulatorParameters(new NetworkSimulatorParameter
                { SendDelayMS = delay, SendJitterMS = 6, SendPacketLossPercent = 2 });
            Debug.Log($"USG-NET UTP delay={delay}ms jitter=6ms loss=2%");
        }

        int east = 0, west = 0, terrain = 0, result = 0;
        void CountLoads(Scene scene, LoadSceneMode mode)
        {
            switch (scene.path)
            {
                case Paths.East: east++; break;
                case Paths.West: west++; break;
                case Paths.Terrain: terrain++; break;
                case Paths.Plain: result++; break;
            }
        }
        SceneManager.sceneLoaded += CountLoads;
        try
        {
            await using var host = new UnitySceneHost(Paths.Catalog());
            if (server) await ServerAsync(host, manager, prefab);
            else await ClientAsync(host, manager, role == "late");
        }
        finally { SceneManager.sceneLoaded -= CountLoads; }
        Debug.Log($"USG-NET loads east={east} west={west} terrain={terrain} result={result}");
        Check(east == 1 && west == 1 && terrain == 1 && result == 0, "unexpected scene load");
        Check(!Loaded(Paths.East) && !Loaded(Paths.West) && !Loaded(Paths.Terrain) && !Loaded(Paths.Audio),
            "final local release");
        manager.Shutdown();
        await WaitAsync(() => !manager.IsListening && !manager.ShutdownInProgress, "shutdown");
    }

    /// <summary>二つのラウンドの開始を決め、切断時に残るプレイヤーの利用権を検査する。</summary>
    private static async Task ServerAsync(UnitySceneHost host, NetworkManager manager, GameObject prefab)
    {
        VerifyFilters(manager.SceneManager);
        manager.SceneManager.DisableValidationWarnings(true);
        using var filter = manager.SceneManager.ExcludeLocalScenes(host.Runtime.Catalog);
        await using var match = new SceneSession<ulong>(host.Root);
        await using var peers = match.BindNetcode(manager);
        await using var timeline = new SceneTimeline(match.Scope);
        match.BeginRound(1);
        await EnterAsync(timeline);
        var signal = UnityEngine.Object.Instantiate(prefab).GetComponent<ReadySignal>();
        signal.Connections = peers;
        signal.GetComponent<NetworkObject>().Spawn();
        signal.Stage.Value = Waiting;
        Debug.Log("USG-NET LISTEN");
        await WaitAsync(() => signal.Received >= 3, "first ready");
        Check(signal.Accepted == 1 && match.TryStart(1) && !match.TryStart(1), "start once");
        signal.Attacker = manager.ConnectedClientsIds[0];
        signal.Stage.Value = InProgress;
        Debug.Log($"USG-NET round 1 started stage={signal.Stage.Value} reports={signal.Received}");
        await WaitAsync(() => signal.Received >= 6 && signal.GuardTick.Value == StrikeTick, "late input");
        Check(peers.Count == 2 && match.ReadyCount == 2 && signal.Accepted == 2 && !match.TryStart(1), "late join");

        var first = await OwnAudioAsync(peers, manager.ConnectedClientsIds[0]);
        var second = await OwnAudioAsync(peers, manager.ConnectedClientsIds[1]);
        Check(first.InstanceId == second.InstanceId && host.Runtime.Explain("Audio").Owners.Count == 2, "sharing");
        match.BeginRound(2);
        Check(!match.TryStart(2, 2), "stale reports");
        signal.Stage.Value = NextRound;
        await SwitchAsync(timeline, signal.GuardTick.Value);
        await WaitAsync(() => signal.Received >= 12, "second ready");
        Check(signal.Accepted == 4 && match.TryStart(2, 2) && !match.TryStart(2), "second round");
        signal.Stage.Value = FirstExit;
        await WaitAsync(() => peers.Count == 1, "first exit");
        await peers.WhenSettled;
        Check(first.IsValid != second.IsValid && host.Runtime.Explain("Audio").Owners.Count == 1 &&
            match.ReadyCount == 1 && Loaded(Paths.Audio), "one remaining");
        signal.Stage.Value = LastExit;
        await WaitAsync(() => peers.Count == 0, "last exit");
        await peers.WhenSettled;
        Check(!first.IsValid && !second.IsValid && !Loaded(Paths.Audio) && Loaded(Paths.Terrain), "last exit");
        Debug.Log($"USG-NET ready={signal.Accepted}/{signal.Received} starts=2 audio owners=2,1,0");
        await FinishAsync(timeline);
    }

    /// <summary>参加者ごとに同じサウンドシーンを保持する。</summary>
    private static async Task<SceneLease> OwnAudioAsync(SceneConnections<ulong, ulong> peers, ulong id)
    {
        Check(peers.TryGet(id, out var player), "sender");
        return await player.Scope.RunAsync("Audio");
    }

    /// <summary>途中参加者は現在の状態を受け取り、完了済みのラウンドを開始し直さない。</summary>
    private static async Task ClientAsync(UnitySceneHost host, NetworkManager manager, bool late)
    {
        await WaitAsync(() => manager.IsConnectedClient && ReadySignal.Current && ReadySignal.Current.IsSpawned,
            "synchronization");
        var signal = ReadySignal.Current;
        Debug.Log($"USG-NET connected={manager.LocalClientId} initial={signal.Stage.Value} late={late}");
        await WaitAsync(() => signal.Stage.Value > 0, "server snapshot");
        Check(signal.Stage.Value == (late ? InProgress : Waiting), "initial snapshot " + signal.Stage.Value);
        Debug.Log($"USG-NET snapshot={signal.Stage.Value}");
        await using var timeline = new SceneTimeline(host.Root);
        await EnterAsync(timeline);
        if (late) signal.GuardRpc(StrikeTick);
        Report(signal, 1);
        if (!late)
        {
            await WaitAsync(() => signal.Stage.Value == InProgress, "start");
            Debug.Log("USG-NET JOIN-NEXT");
        }
        await WaitAsync(() => signal.Stage.Value == NextRound && signal.GuardTick.Value == StrikeTick, "next round");
        await SwitchAsync(timeline, signal.GuardTick.Value);
        Report(signal, 2);
        await WaitAsync(() => signal.Stage.Value == (late ? LastExit : FirstExit), "exit permission");
        await FinishAsync(timeline);
    }

    /// <summary>前回分と同じラウンドの重複分を意図的に送る。</summary>
    private static void Report(ReadySignal signal, ulong round)
    {
        signal.ReadyRpc(round - 1);
        signal.ReadyRpc(round);
        signal.ReadyRpc(round);
    }

    /// <summary>誤った予測を取り消してから最初のエリアを確定する。途中参加の自動同期による二重ロードも検出する。</summary>
    private static async Task EnterAsync(SceneTimeline timeline)
    {
        Check(!Loaded(Paths.Terrain) && !Loaded(Paths.East) && !Loaded(Paths.West), "local scenes excluded");
        timeline.Set(100, "B");
        Check(timeline.RollbackFrom(100) == 1 && !Loaded(Paths.West), "prediction");
        timeline.Set(100, "A");
        await timeline.ConfirmThroughAsync(100);
        Check(Loaded(Paths.East) && Loaded(Paths.Terrain) && !Loaded(Paths.West), "first area");
        Check(SimulateStrike(timeline, 0) == 0, "predicted knockout");
    }

    /// <summary>攻撃直前の体力 1 から計算する。予測と再計算の両方が同じ処理を使う。</summary>
    private static int SimulateStrike(SceneTimeline timeline, int guardTick)
    {
        int health = 1;
        if (guardTick != StrikeTick) health--;
        if (health == 0)
        {
            timeline.Release(StrikeTick);
            timeline.Set(StrikeTick + 1, "Plain");
        }
        else timeline.Set(StrikeTick, "B");
        return health;
    }

    /// <summary>相手の防御が届いたら退出と結果画面を撤回し、別エリアで対戦を続ける。</summary>
    private static async Task SwitchAsync(SceneTimeline timeline, int guardTick)
    {
        var terrain = SceneManager.GetSceneByPath(Paths.Terrain);
        Check(Loaded(Paths.East) && !Loaded(Paths.Plain) && timeline.PendingCount == 2, "waiting for server");
        Check(timeline.RollbackFrom(StrikeTick) == 2, "rollback");
        Check(SimulateStrike(timeline, guardTick) == 1, "confirmed guard");
        Check(!Loaded(Paths.West) && Loaded(Paths.East), "wait for confirmation");
        await timeline.ConfirmThroughAsync(StrikeTick + 1);
        var west = timeline.Current;
        await timeline.ConfirmThroughAsync(StrikeTick + 1);
        Check(west.HasValue && west == timeline.Current && Loaded(Paths.West) && !Loaded(Paths.East) &&
            !Loaded(Paths.Plain) && terrain == SceneManager.GetSceneByPath(Paths.Terrain), "handoff");
        Debug.Log($"USG-NET confirmed guard={guardTick} health=1 revoked knockout");
    }

    /// <summary>確定した終了時だけエリアを解放する。</summary>
    private static async Task FinishAsync(SceneTimeline timeline)
    {
        timeline.Release(300);
        await timeline.ConfirmThroughAsync(300);
        Check(!timeline.Current.HasValue && !Loaded(Paths.West) && !Loaded(Paths.Terrain), "confirmed exit");
    }

    /// <summary>同名シーン、既存の拒否条件、登録順と異なる解除の順序を検査する。</summary>
    private static void VerifyFilters(NetworkSceneManager scenes)
    {
        NetworkSceneManager.VerifySceneBeforeLoadingDelegateHandler original = (_, name, _) => name != "Plain";
        scenes.VerifySceneBeforeLoading = original;
        var one = new SceneCatalog(new[] { SceneDefinition.ForAsset("A", Paths.East) });
        var east = scenes.ExcludeLocalScenes(one);
        bool Accept(string path, string name) =>
            scenes.VerifySceneBeforeLoading(SceneUtility.GetBuildIndexByScenePath(path), name, LoadSceneMode.Additive);
        Check(!Accept(Paths.East, "Area") && Accept(Paths.West, "Area") && !Accept(Paths.Plain, "Plain"), "filter");
        using (scenes.ExcludeLocalScenes(Paths.Catalog()))
        {
            east.Dispose();
            Check(!Accept(Paths.East, "Area"), "nested filter");
        }
        Check(scenes.VerifySceneBeforeLoading == original, "filter restore");
        scenes.VerifySceneBeforeLoading = null;
    }

    /// <summary>フルパスで実際の物理シーンを調べる。</summary>
    private static bool Loaded(string path) => SceneManager.GetSceneByPath(path).isLoaded;

    /// <summary>フレームを進めながら条件を待ち、通信停止時に待機箇所をエラーとして返す。</summary>
    private static async Task WaitAsync(Func<bool> condition, string operation)
    {
        double limit = Time.realtimeSinceStartupAsDouble + 45;
        while (!condition())
        {
            if (Time.realtimeSinceStartupAsDouble > limit) throw new TimeoutException(operation);
            await Awaitable.NextFrameAsync();
        }
    }

    /// <summary>期待と違う結果を終了コードとログに残す。</summary>
    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}
