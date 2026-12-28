using System;
using System.Threading;

namespace USceneGraph
{
    public sealed partial class SceneRuntime
    {
        private readonly TimeSpan _timeout;
        private readonly TimeSpan _grace;
        private int _stalledLoads;

        private static TimeSpan CheckDuration(TimeSpan value, string name, bool grace)
        {
            if ((!grace && value == Timeout.InfiniteTimeSpan) ||
                (value.TotalMilliseconds >= (grace ? 0 : 1) && value.TotalMilliseconds <= int.MaxValue))
                return value;
            throw new ArgumentOutOfRangeException(name);
        }

        private void Watch(Node node, Operation op)
        {
            if (_timeout == Timeout.InfiniteTimeSpan) return;
            op.Timer = new Timer(_ => Post(() => Expire(node, op)), null, _timeout, Timeout.InfiniteTimeSpan);
        }

        private void Expire(Node node, Operation op)
        {
            if (node.Work != op) return;
            if (op.Timeout == null)
            {
                op.Timeout = new TimeoutException($"{op.Phase} exceeded {_timeout} for {op.InstanceId}.");
                op.Timer!.Change(_grace, Timeout.InfiniteTimeSpan);
                Trace(SceneEventKind.Deadline, node.Id, op.Phase, op, error: op.Timeout);
                _effects.Enqueue(() => SignalCancellation(op.Source, op.InstanceId, op.Phase));
                return;
            }

            // No acknowledgement. The original operation still owns its native slot,
            // so a manual retry is unsafe until its completion is observed.
            if (op.Phase == ScenePhase.Loading) ++_stalledLoads;
            Quarantine(node, op.Phase, op.Timeout);
        }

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
                // A successful late stop must not be repeated. Only the unload remains.
                node.RetryPhase = ScenePhase.Unloading;
                Propagate(node, null);
            }
        }

        private void RejectStalledLoads()
        {
            // With no native slot able to make progress, a queued parent must fail too.
            while (_ready.First != null)
            {
                var node = _ready.First.Value;
                _ready.RemoveFirst();
                node.Queued = null;
                if (node.Target != SceneMode.None)
                    FailRequests(node, ScenePhase.Loading, new TimeoutException("All native load slots are quarantined."));
            }
        }
    }
}
