using System;
using System.Collections.Generic;

namespace USceneGraph
{
    public sealed class SceneDemand
    {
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

        public SceneMode Mode { get; }
        public string Reason { get; }
        public string? OwnerPath { get; }
        public long? ScopeId { get; }
        public long? RequestId { get; }
        public long? LeaseId { get; }
        public SceneInstanceId? Parent { get; }
        /// <summary>Present only for this runtime's automatic Hold, never inferred from a scope name.</summary>
        public ScenePreload? Preload { get; }
    }

    public sealed class SceneSnapshot
    {
        internal SceneSnapshot(SceneInstanceId id, long activationId, long? operationId, ScenePhase phase,
            SceneMode target, List<SceneDemand> owners, List<SceneDemand> pending)
        {
            InstanceId = id;
            ActivationId = activationId;
            OperationId = operationId;
            Phase = phase;
            Target = target;
            Owners = owners.AsReadOnly();
            Pending = pending.AsReadOnly();
        }

        public SceneInstanceId InstanceId { get; }
        public long ActivationId { get; }
        public long? OperationId { get; }
        public TimeSpan? OperationElapsed { get; internal set; }
        public int ObserverCount { get; internal set; }
        public ScenePreload? Preload { get; internal set; }
        public bool IsIsolated { get; internal set; }
        public bool IsRecovering { get; internal set; }
        public ScenePhase? RetryPhase { get; internal set; }
        /// <summary>Coordinator eligibility only. The host must also confirm a safe retry.</summary>
        public bool CanRetryCleanup { get; internal set; }
        public SceneOperationException? LastFailure { get; internal set; }
        public ScenePhase Phase { get; }
        public SceneMode Target { get; }
        public IReadOnlyList<SceneDemand> Owners { get; }
        public IReadOnlyList<SceneDemand> Pending { get; }
    }
}
