using System;
using System.Collections.Generic;

namespace USceneGraph
{
    public enum SceneEventKind
    {
        Requested, Granted, Cancelled, Rejected, Released, Lost,
        Begin, End, Deadline, Quarantined, Retry, ExternalLoss, Ignored, CallbackFailed, InstanceFault
    }

    /// <summary>A bounded diagnostic entry. Reason strings are supplied by the host.</summary>
    public sealed class SceneEvent
    {
        internal SceneEvent(long sequence, SceneEventKind kind, SceneInstanceId instanceId,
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

        public long Sequence { get; }
        public DateTimeOffset Timestamp { get; }
        public SceneEventKind Kind { get; }
        public SceneInstanceId InstanceId { get; }
        public ScenePhase Phase { get; }
        public long? OperationId { get; }
        public string? OwnerPath { get; }
        public long? ScopeId { get; }
        public long? RequestId { get; }
        public long? LeaseId { get; }
        public string? Reason { get; }
        public string? ErrorType { get; }
        public SceneMode? Mode { get; }
        public long? ActivationId { get; }
        /// <summary>Time since the operation began on End, Deadline and Quarantined events.</summary>
        public TimeSpan? Elapsed { get; }
    }

    public sealed partial class SceneRuntime
    {
        private readonly Queue<SceneEvent> _history = new();
        private readonly int _capacity;
        private long _sequence;

        public IReadOnlyList<SceneEvent> History()
        {
            lock (_gate) return Array.AsReadOnly(_history.ToArray());
        }

        private void Trace(SceneEventKind kind, SceneInstanceId id, ScenePhase phase,
            Operation? operation = null, Request? request = null, SceneLease? lease = null, Exception? error = null)
        {
            if (_capacity == 0) return;
            lock (_gate)
            {
                _revision++;
                if (_history.Count == _capacity) _history.Dequeue();
                _history.Enqueue(new SceneEvent(++_sequence, kind, id, phase, operation?.Id,
                    lease?.Owner ?? request?.Scope, lease?.RequestId ?? request?.Id, lease?.LeaseId,
                    lease?.Reason ?? request?.Reason, error?.GetType().Name, lease?.Mode ?? request?.Mode,
                    lease?.Mode == SceneMode.Run ? lease.ActivationId : operation?.Activation?.ActivationId,
                    kind == SceneEventKind.Begin ? null : operation?.Elapsed));
            }
        }
    }
}
