using System;
using System.Collections.Generic;

namespace USceneGraph
{
    /// <summary>シーンが保持される、または取得を待つ理由を一件ずつ表す診断情報。</summary>
    public sealed class SceneDemand
    {
        /// <summary>取得済み、待機中、依存元の各要求を共通の診断情報に変換する。</summary>
        internal SceneDemand(SceneMode mode, string reason, SceneScope? scope = null, long? request = null,
            long? lease = null, SceneInstanceId? parent = null, ScenePreload? preload = null)
        {
            Mode = mode;
            Reason = reason;
            OwnerPath = scope?.Path;
            ScopeId = scope?.ScopeId;
            RequestId = request;
            LeaseId = lease;
            Parent = parent;
            Preload = preload;
        }

        /// <summary>所有者が必要としているモード。実際の状態はシーン全体の要求から決まる。</summary>
        public SceneMode Mode { get; }

        /// <summary>取得時に渡された用途、または依存関係を表す説明。</summary>
        public string Reason { get; }

        /// <summary>直接取得したスコープの階層パス。必須依存の場合は Parent を参照する。</summary>
        public string? OwnerPath { get; }

        /// <summary>同名の所有スコープを区別するランタイム内の番号。</summary>
        public long? ScopeId { get; }

        /// <summary>取得を要求した時点の番号。履歴の Requested と照合できる。</summary>
        public long? RequestId { get; }

        /// <summary>取得成立後の貸出番号。待機中の要求にはまだ割り当てられない。</summary>
        public long? LeaseId { get; }

        /// <summary>必須依存としてこのシーンを要求した親の物理インスタンス。</summary>
        public SceneInstanceId? Parent { get; }

        /// <summary>ランタイムの自動先読みで追加された Hold の判断根拠。手動の保持には設定されない。</summary>
        public ScenePreload? Preload { get; }
    }

    /// <summary>特定の時点における一つのシーンの実状態、要求、処理中の障害を表す。</summary>
    public sealed class SceneSnapshot
    {
        /// <summary>一つの物理世代について、状態、各要求の根拠と障害の情報をまとめる。</summary>
        internal SceneSnapshot(SceneInstanceId id, long activationId, long? operationId, ScenePhase phase,
            SceneMode target, List<SceneDemand>? owners, List<SceneDemand>? pending)
        {
            InstanceId = id;
            ActivationId = activationId;
            OperationId = operationId;
            Phase = phase;
            Target = target;
            Owners = owners == null ? Array.Empty<SceneDemand>() : owners.AsReadOnly();
            Pending = pending == null ? Array.Empty<SceneDemand>() : pending.AsReadOnly();
        }

        /// <summary>診断対象のシーンキーとロード世代。</summary>
        public SceneInstanceId InstanceId { get; }

        /// <summary>同じロード世代の再起動を区別する番号。</summary>
        public long ActivationId { get; }

        /// <summary>進行中の物理操作をイベント履歴と照合するための番号。</summary>
        public long? OperationId { get; }

        /// <summary>取得時点の処理経過時間。処理がないときは null。</summary>
        public TimeSpan? OperationElapsed { get; internal set; }

        /// <summary>公開物の監視数。監視だけでシーンが保持されることはない。</summary>
        public int ObserverCount { get; internal set; }

        /// <summary>このシーンに対する先読みの採否、理由、または利用状況。</summary>
        public ScenePreload? Preload { get; internal set; }

        /// <summary>自身または必須依存の障害により通常の取得を止めているかどうか。</summary>
        public bool IsIsolated { get; internal set; }

        /// <summary>ランタイムがこの世代の後始末を再試行しているかどうか。</summary>
        public bool IsRecovering { get; internal set; }

        /// <summary>再試行時に必要な処理。停止済みならアンロードから再開する。</summary>
        public ScenePhase? RetryPhase { get; internal set; }

        /// <summary>ランタイム上で再試行を受け付けられる状態かどうか。物理操作の安全性はホストでも確認すること。</summary>
        public bool CanRetryCleanup { get; internal set; }

        /// <summary>最後に記録した障害とその依存経路。</summary>
        public SceneOperationException? LastFailure { get; internal set; }

        /// <summary>診断時点のロード、起動、停止、解放などの実状態。</summary>
        public ScenePhase Phase { get; }

        /// <summary>現在の要求を満たすためにランタイムが目指すモード。</summary>
        public SceneMode Target { get; }

        /// <summary>成立済みの直接取得と、親シーンからの必須依存による保持。</summary>
        public IReadOnlyList<SceneDemand> Owners { get; }

        /// <summary>取得条件を満たすのを待っている要求。成立済みの保持とは区別する。</summary>
        public IReadOnlyList<SceneDemand> Pending { get; }
    }
}
