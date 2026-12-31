using Unity.Netcode;
using USceneGraph.Multiplayer;

/// <summary>サーバーが現在の進行を配信し、クライアントがロード完了を送る通信例。</summary>
public sealed class ReadySignal : NetworkBehaviour
{
    /// <summary>検証用 Player 内に一つだけ生成する同期オブジェクト。</summary>
    public static ReadySignal Current { get; private set; }

    /// <summary>途中参加者にも現在の値が届く。更新できるのはサーバーだけ。</summary>
    public readonly NetworkVariable<int> Stage = new();

    /// <summary>サーバーが相手から受理した防御入力の tick。0 は未受信。</summary>
    public readonly NetworkVariable<int> GuardTick = new();

    /// <summary>先に参加した攻撃側の ID。相手の防御入力を代理で送ることはできない。</summary>
    public ulong Attacker { private get; set; }

    /// <summary>サーバーで接続済みのプレイヤーを引くための所有権管理。</summary>
    public SceneConnections<ulong, ulong> Connections { private get; set; }

    /// <summary>誤った準備完了報告を含む受信数。検証の待ち合わせに使う。</summary>
    public int Received { get; private set; }

    /// <summary>重複や古いラウンドを除いた、サーバーが受理した報告数。</summary>
    public int Accepted { get; private set; }

    /// <summary>サーバーと各参加者が生成を検出できるようにする。</summary>
    public override void OnNetworkSpawn() => Current = this;

    /// <summary>プロセスを終了する前に参照を解放する。</summary>
    public override void OnNetworkDespawn() => Current = null;

    /// <summary>送信者を受信情報から特定する。クライアントからプレイヤー ID を受け取らない。</summary>
    /// <param name="round">ロード開始時点のラウンド。</param>
    /// <param name="rpc">NGO が受信時に設定する送信元情報。</param>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void ReadyRpc(ulong round, RpcParams rpc = default)
    {
        Received++;
        if (Connections.TryGet(rpc.Receive.SenderClientId, out var player) && player.TryMarkReady(round))
            Accepted++;
    }

    /// <summary>対戦相手の入力をサーバーで確認して確定する。シーンのキーは送信しない。</summary>
    /// <param name="tick">防御ボタンを押した tick。</param>
    /// <param name="rpc">NGO の受信情報。</param>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void GuardRpc(int tick, RpcParams rpc = default)
    {
        ulong sender = rpc.Receive.SenderClientId;
        if (Stage.Value != NetworkMatch.InProgress || tick != NetworkMatch.StrikeTick || GuardTick.Value != 0) return;
        if (sender != Attacker && Connections.TryGet(sender, out _)) GuardTick.Value = tick;
    }
}
