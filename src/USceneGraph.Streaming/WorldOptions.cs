using System;
using System.Collections.Generic;

namespace USceneGraph.Streaming
{
    /// <summary>稼働、先読み、退出猶予と取得制限を指定するワールド共通の設定。</summary>
    public sealed class WorldOptions
    {
        /// <summary>区画との距離がこの値以下になると Run を要求する。</summary>
        public double EnterRadius { get; set; } = 100;

        /// <summary>稼働中の区画はこの距離まで Run を維持する。進入半径以上を指定する。</summary>
        public double ExitRadius { get; set; } = 140;

        /// <summary>退出半径を超えた後も稼働を維持する秒数。0 で猶予を設けない。</summary>
        public double ExitGraceSeconds { get; set; } = 3;

        /// <summary>稼働範囲の外で Hold する距離。0 で無効。有効時は退出半径以上を指定する。</summary>
        public double PreloadRadius { get; set; }

        /// <summary>取得失敗や容量超過の後に、同じ要求を再試行するまでの秒数。</summary>
        public double RetrySeconds { get; set; } = 1;

        /// <summary>観測位置に応じて一度に開始する取得の最大件数。</summary>
        public int ConcurrentRequests { get; set; } = 4;

        /// <summary>依存先や他の所有者が保持するシーンを含めた常駐予算。単位は MiB。</summary>
        public long MaxResidentMiB { get; set; } = long.MaxValue;

        /// <summary>起動後に地形や出現地点の準備完了を判定する任意の関数。</summary>
        public Func<WorldArea, SceneLease, bool>? Ready { get; set; }

        /// <summary>半径、時間、予算と同時取得数を検証する。</summary>
        /// <returns>検証した設定の複製。</returns>
        /// <exception cref="ArgumentOutOfRangeException">半径の大小関係や数値の範囲が不正な場合。</exception>
        public WorldOptions Validate()
        {
            if (!WorldPoint.Finite(EnterRadius) || !WorldPoint.Finite(ExitRadius) ||
                !WorldPoint.Finite(ExitGraceSeconds) || !WorldPoint.Finite(PreloadRadius) ||
                !WorldPoint.Finite(RetrySeconds) || EnterRadius < 0 || ExitRadius < EnterRadius ||
                ExitGraceSeconds < 0 || RetrySeconds <= 0 || (PreloadRadius != 0 && PreloadRadius < ExitRadius) ||
                MaxResidentMiB < 0 || ConcurrentRequests <= 0)
                throw new ArgumentOutOfRangeException(nameof(WorldOptions));
            return (WorldOptions)MemberwiseClone();
        }
    }

    /// <summary>観測要求に対する一つの区画の稼働状態。</summary>
    public enum AreaState
    {
        /// <summary>必要なモードでの取得がまだ完了していない。</summary>
        Waiting,

        /// <summary>起動済みで直近の準備確認に成功した。</summary>
        Active,

        /// <summary>退出半径を超えた後、猶予時間が終わるのを待っている。</summary>
        Grace,

        /// <summary>先読み用にロードし、稼働要求は出していない。</summary>
        Held,

        /// <summary>起動しているが、直近の準備確認に成功していない。</summary>
        NotReady,

        /// <summary>取得に失敗し、再試行を待っている。</summary>
        Failed,

        /// <summary>常駐予算に収まらないため取得を見合わせている。</summary>
        BudgetExceeded
    }

    /// <summary>移動要求が完了した理由。</summary>
    public enum TransferStatus
    {
        /// <summary>ゲーム側の移動と観測位置の変更が確定した。</summary>
        Arrived,

        /// <summary>別の移動要求などによって元の要求が無効になった。</summary>
        Superseded,

        /// <summary>対象区画がないか、準備確認、追加検証または移動の確定が成立しなかった。</summary>
        NotReady,

        /// <summary>移動前後の区画を同時に保持する容量が不足している。</summary>
        BudgetExceeded,

        /// <summary>取得や移動処理で例外が発生した。</summary>
        Failed,

        /// <summary>呼び出し元のキャンセル要求で中止した。</summary>
        Cancelled,

        /// <summary>ワールドの終了により移動を中止した。</summary>
        Disposed
    }

    /// <summary>ある区画の直近の要求と準備状態。</summary>
    public sealed class AreaSnapshot
    {
        /// <summary>エリアの状態、観測者数、解放までの猶予などを診断用に記録する。</summary>
        internal AreaSnapshot(SceneKey key, AreaState state, int observers, double remaining,
            bool visible, long? scope, string? error)
        {
            Key = key;
            State = state;
            Observers = observers;
            RemainingSeconds = remaining;
            Visible = visible;
            ScopeId = scope;
            Error = error;
        }

        /// <summary>対象シーンのキー。</summary>
        public SceneKey Key { get; }

        /// <summary>要求モード、準備確認と失敗情報から得た状態。</summary>
        public AreaState State { get; }

        /// <summary>この区画の進入半径内にいる観測者数。</summary>
        public int Observers { get; }

        /// <summary>退出猶予の残り秒数。猶予中でなければ 0。</summary>
        public double RemainingSeconds { get; }

        /// <summary>進入半径内に観測者がいて、直近の準備確認が成功したか。</summary>
        public bool Visible { get; }

        /// <summary>観測者のために区画を保持するスコープ ID。未取得なら未設定。</summary>
        public long? ScopeId { get; }

        /// <summary>取得を妨げた直近の失敗理由。</summary>
        public string? Error { get; }
    }

    /// <summary>ワールドの直近の観測計画と、ロードや移動の進行状況。</summary>
    public sealed class WorldSnapshot
    {
        /// <summary>同じ更新時点のエリア状態をまとめる。</summary>
        internal WorldSnapshot(long revision, int observers, int inspected, bool busy, long? transfer,
            AreaSnapshot[] areas, string? error)
        {
            Revision = revision;
            Observers = observers;
            Inspected = inspected;
            Busy = busy;
            TransferId = transfer;
            Areas = Array.AsReadOnly(areas);
            LastError = error;
        }

        /// <summary>最新の観測計画の世代番号。</summary>
        public long Revision { get; }

        /// <summary>管理中の観測者数。</summary>
        public int Observers { get; }

        /// <summary>最新の近傍検索で調べた候補数の合計。異なる観測者の候補は別々に数える。</summary>
        public int Inspected { get; }

        /// <summary>観測計画をシーンの取得や解放に反映しているか。</summary>
        public bool Busy { get; }

        /// <summary>現在の移動要求の ID。移動要求がなければ未設定。</summary>
        public long? TransferId { get; }

        /// <summary>最新の計画が要求する区画の診断情報。</summary>
        public IReadOnlyList<AreaSnapshot> Areas { get; }

        /// <summary>ワールド処理で最後に記録されたエラーメッセージ。</summary>
        public string? LastError { get; }
    }

    /// <summary>一回の移動の結果。移動が成立したかは Arrived で判定できる。</summary>
    public readonly struct TransferResult
    {
        /// <summary>移動結果の区分。</summary>
        public TransferStatus Status { get; }

        /// <summary>この要求の進行状況と結果を対応付ける識別子。</summary>
        public long TransferId { get; }

        /// <summary>処理が例外で失敗した場合の例外情報。</summary>
        public Exception? Error { get; }

        /// <summary>移動先への切り替えが確定したか。</summary>
        public bool Arrived => Status == TransferStatus.Arrived;

        /// <summary>移動要求の結果を要求元へ返すために記録する。</summary>
        internal TransferResult(long id, TransferStatus status, Exception? error = null)
        {
            TransferId = id;
            Status = status;
            Error = error;
        }
    }
}
