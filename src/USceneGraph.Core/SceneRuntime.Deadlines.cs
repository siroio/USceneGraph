using System;
using System.Threading;

namespace USceneGraph
{
    public sealed partial class SceneRuntime
    {
        /// <summary>一つの物理操作の締め切り。無限なら監視を開始しない。</summary>
        private readonly TimeSpan _timeout;

        /// <summary>中止を通知してから隔離するまでに完了を待つ猶予。</summary>
        private readonly TimeSpan _grace;

        /// <summary>期限と猶予を過ぎても物理ロード枠を占有している件数。</summary>
        private int _stalledLoads;

        /// <summary>タイマーで扱える長さか検証し、締め切りに限って無限の指定を許可する。</summary>
        private static TimeSpan CheckDuration(TimeSpan value, string name, bool grace)
        {
            if ((!grace && value == Timeout.InfiniteTimeSpan) ||
                (value.TotalMilliseconds >= (grace ? 0 : 1) && value.TotalMilliseconds <= int.MaxValue))
                return value;
            throw new ArgumentOutOfRangeException(name);
        }

        /// <summary>現在の操作にだけ適用される期限監視を開始する。</summary>
        private void Watch(Operation operation)
        {
            if (_timeout == Timeout.InfiniteTimeSpan) return;
            operation.Timer = new Timer(static state =>
            {
                var op = (Operation)state!;
                op.Runtime.Post(op, static (runtime, timed) => runtime.Expire(timed.Target, timed));
            }, operation, _timeout, Timeout.InfiniteTimeSpan);
        }

        /// <summary>最初の期限で中止を通知し、猶予後も応答がなければ物理操作の所有権を残したまま隔離する。</summary>
        private void Expire(Node node, Operation op)
        {
            if (node.Work != op) return;
            if (op.Timeout == null)
            {
                op.Timeout = new TimeoutException($"{op.Phase} exceeded {_timeout} for {op.InstanceId}.");
                op.Timer!.Change(_grace, Timeout.InfiniteTimeSpan);
                Trace(SceneEventKind.Deadline, node.Id, op.Phase, op, error: op.Timeout);
                CancelAfterUnlock(op);
                return;
            }

            if (op.Phase == ScenePhase.Loading) ++_stalledLoads;
            Quarantine(node, op, op.Timeout);
        }

        /// <summary>隔離後に届いた完了を反映する。停止が成功した場合は再停止せずアンロードから再開できるようにする。</summary>
        private void CompleteLate(Node node, Operation op, Exception? error)
        {
            if ((op.Phase == ScenePhase.Loading && node.Instance == null) ||
                (op.Phase == ScenePhase.Unloading && error == null))
            {
                node.Instance = null;
                node.Phase = ScenePhase.Absent;
                EndUnload(node);
                Mark(node);
            }
            else if (op.Phase == ScenePhase.Stopping && error == null)
            {
                node.RetryPhase = ScenePhase.Unloading;
                Propagate(node, null);
            }
        }

        /// <summary>全ロード枠が応答しない場合に、進めなくなった待機要求を失敗させる。</summary>
        private void RejectStalledLoads()
        {
            while (_ready.First != null)
            {
                var node = _ready.First.Value;
                _ready.RemoveFirst();
                if (node.Target != SceneMode.None)
                    FailRequests(node, ScenePhase.Loading, new TimeoutException("All native load slots are quarantined."));
            }
        }
    }
}
