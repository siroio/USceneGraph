using System;
using System.Collections.Generic;

namespace USceneGraph
{
    /// <summary>シーンの要求から終了処理までに記録されるイベントの種類。</summary>
    public enum SceneEventKind
    {
        /// <summary>取得要求を受け付けた。</summary>
        Requested,

        /// <summary>要求したモードを満たす取得を付与した。</summary>
        Granted,

        /// <summary>成立前の要求が取り消された。</summary>
        Cancelled,

        /// <summary>要求を満たせず、取得を付与できませんでした。</summary>
        Rejected,

        /// <summary>所有者の取得を返却した。</summary>
        Released,

        /// <summary>障害や消失で成立済みの取得が失効した。</summary>
        Lost,

        /// <summary>物理操作を開始した。</summary>
        Begin,

        /// <summary>物理操作の完了を受け取った。失敗時はエラー種別を伴う。</summary>
        End,

        /// <summary>実行期限に達し、中止を要求した。</summary>
        Deadline,

        /// <summary>安全な復旧のために対象を隔離した。</summary>
        Quarantined,

        /// <summary>隔離中の世代の回収を再試行した。</summary>
        Retry,

        /// <summary>ホストが予定外のアンロードを検出した。</summary>
        ExternalLoss,

        /// <summary>適用できない古い通知などを無視した。</summary>
        Ignored,

        /// <summary>監視やキャンセルの通知先が例外を送出した。</summary>
        CallbackFailed,

        /// <summary>ホストが物理インスタンスの障害を報告した。</summary>
        InstanceFault
    }

    /// <summary>ランタイムの履歴に残す一件の操作記録。ID で要求、取得、物理操作を関連付けられる。</summary>
    public sealed class SceneEvent
    {
        /// <summary>履歴の値だけを記録する。所有スコープやシーンの実体は保持しない。</summary>
        internal readonly struct Record
        {
            /// <summary>操作と要求に関する情報を、後から対応付けられる一件の記録に変換する。</summary>
            internal Record(long sequence, SceneEventKind kind, SceneInstanceId instanceId,
                ScenePhase phase, long? operationId, SceneScope? owner, long? requestId, long? leaseId,
                string? reason, string? errorType, SceneMode? mode, long? activationId, TimeSpan? elapsed)
            {
                Sequence = sequence;
                Timestamp = DateTimeOffset.UtcNow;
                Kind = kind;
                InstanceId = instanceId;
                Phase = phase;
                OperationId = operationId;
                OwnerPath = owner?.Path;
                ScopeId = owner?.ScopeId;
                RequestId = requestId;
                LeaseId = leaseId;
                Reason = reason;
                ErrorType = errorType;
                Mode = mode;
                ActivationId = activationId;
                Elapsed = elapsed;
            }

            /// <summary>同一ランタイム内での発生順を示す連番。</summary>
            internal long Sequence { get; }

            /// <summary>記録時点の UTC 日時。</summary>
            internal DateTimeOffset Timestamp { get; }

            /// <summary>このイベントの発生理由。</summary>
            internal SceneEventKind Kind { get; }

            /// <summary>対象となったシーンとロード世代。</summary>
            internal SceneInstanceId InstanceId { get; }

            /// <summary>記録時のシーンの処理段階。</summary>
            internal ScenePhase Phase { get; }

            /// <summary>処理の開始と終了を照合する番号。物理操作以外では null の場合がある。</summary>
            internal long? OperationId { get; }

            /// <summary>要求または取得を所有するスコープのパス。</summary>
            internal string? OwnerPath { get; }

            /// <summary>同じ階層パスの所有者を区別する番号。</summary>
            internal long? ScopeId { get; }

            /// <summary>待機開始から取得成立までを追跡する要求番号。</summary>
            internal long? RequestId { get; }

            /// <summary>取得成立後から返却または失効までを追跡する番号。</summary>
            internal long? LeaseId { get; }

            /// <summary>取得元が指定した用途。利用者の入力を含む場合がある。</summary>
            internal string? Reason { get; }

            /// <summary>失敗の原因となった例外型の名前。</summary>
            internal string? ErrorType { get; }

            /// <summary>要求または取得に対応する保持モード。</summary>
            internal SceneMode? Mode { get; }

            /// <summary>イベントに対応する起動の番号。</summary>
            internal long? ActivationId { get; }

            /// <summary>操作開始からイベントを記録するまでの経過時間。開始時などは null。</summary>
            internal TimeSpan? Elapsed { get; }
        }

        /// <summary>呼び出し元に渡した履歴から、以後も読み出せる不変の値。</summary>
        private readonly Record _record;

        /// <summary>履歴が参照されたときだけ、記録に対応する公開オブジェクトを作る。</summary>
        internal SceneEvent(in Record record) => _record = record;

        /// <summary>同一ランタイム内での発生順を示す連番。</summary>
        public long Sequence => _record.Sequence;

        /// <summary>記録時点の UTC 日時。</summary>
        public DateTimeOffset Timestamp => _record.Timestamp;

        /// <summary>このイベントの発生理由。</summary>
        public SceneEventKind Kind => _record.Kind;

        /// <summary>対象となったシーンとロード世代。</summary>
        public SceneInstanceId InstanceId => _record.InstanceId;

        /// <summary>記録時のシーンの処理段階。</summary>
        public ScenePhase Phase => _record.Phase;

        /// <summary>処理の開始と終了を照合する番号。物理操作以外では null の場合がある。</summary>
        public long? OperationId => _record.OperationId;

        /// <summary>要求または取得を所有するスコープのパス。</summary>
        public string? OwnerPath => _record.OwnerPath;

        /// <summary>同じ階層パスの所有者を区別する番号。</summary>
        public long? ScopeId => _record.ScopeId;

        /// <summary>待機開始から取得成立までを追跡する要求番号。</summary>
        public long? RequestId => _record.RequestId;

        /// <summary>取得成立後から返却または失効までを追跡する番号。</summary>
        public long? LeaseId => _record.LeaseId;

        /// <summary>取得元が指定した用途。利用者の入力を含む場合がある。</summary>
        public string? Reason => _record.Reason;

        /// <summary>失敗の原因となった例外型の名前。</summary>
        public string? ErrorType => _record.ErrorType;

        /// <summary>要求または取得に対応する保持モード。</summary>
        public SceneMode? Mode => _record.Mode;

        /// <summary>イベントに対応する起動の番号。</summary>
        public long? ActivationId => _record.ActivationId;

        /// <summary>操作開始からイベントを記録するまでの経過時間。開始時などは null。</summary>
        public TimeSpan? Elapsed => _record.Elapsed;
    }

    public sealed partial class SceneRuntime
    {
        /// <summary>まだ読み出されていない履歴。容量に達した後は記録のたびにオブジェクトを作らない。</summary>
        private readonly Queue<SceneEvent.Record> _recent = new();

        /// <summary>一度でも公開した履歴。同じ記録は次のスナップショットからも参照する。</summary>
        private readonly Queue<SceneEvent> _history = new();

        /// <summary>履歴の次の追記まで再利用できる読み取り専用の一覧。</summary>
        private IReadOnlyList<SceneEvent>? _historyView;

        /// <summary>履歴に残すイベントの最大件数。</summary>
        private readonly int _capacity;

        /// <summary>同時に起きたイベントにも順序を付ける診断用の連番。</summary>
        private long _sequence;

        /// <summary>保持している診断イベントを古い順に返す。次の記録まで同じ一覧を再利用する。</summary>
        /// <returns>呼び出し時点で履歴の保存件数に収まっているイベントの一覧。</returns>
        public IReadOnlyList<SceneEvent> History()
        {
            lock (_gate)
            {
                if (_historyView != null) return _historyView;
                while (_recent.Count != 0)
                    _history.Enqueue(new SceneEvent(_recent.Dequeue()));
                return _historyView = Array.AsReadOnly(_history.ToArray());
            }
        }

        /// <summary>操作、要求、取得、失敗を世代ごとの診断履歴に追加する。</summary>
        private void Trace(SceneEventKind kind, SceneInstanceId id, ScenePhase phase,
            Operation? operation = null, (SceneScope Scope, long Id, SceneMode Mode, string Reason)? request = null,
            SceneLease? lease = null, Exception? error = null)
        {
            if (_capacity == 0) return;
            lock (_gate)
            {
                DiagnosticsChanged();
                _historyView = null;
                if (_history.Count + _recent.Count == _capacity)
                {
                    if (_history.Count != 0) _history.Dequeue();
                    else _recent.Dequeue();
                }
                _recent.Enqueue(new SceneEvent.Record(++_sequence, kind, id, phase, operation?.Id,
                    lease?.Owner ?? request?.Scope, lease?.RequestId ?? request?.Id, lease?.LeaseId,
                    lease?.Reason ?? request?.Reason, error?.GetType().Name, lease?.Mode ?? request?.Mode,
                    lease?.Mode == SceneMode.Run ? lease.ActivationId : operation?.Activation?.ActivationId,
                    kind == SceneEventKind.Begin ? null : operation?.Elapsed));
            }
        }
    }
}
