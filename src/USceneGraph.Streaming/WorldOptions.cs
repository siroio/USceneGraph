using System;
using System.Collections.Generic;

namespace USceneGraph.Streaming
{
    public sealed class WorldOptions
    {
        public double EnterRadius { get; set; } = 100;
        public double ExitRadius { get; set; } = 140;
        public double ExitGraceSeconds { get; set; } = 3;
        /// <summary>Zero disables speculative Holds outside the active radius.</summary>
        public double PreloadRadius { get; set; }
        public double RetrySeconds { get; set; } = 1;
        public int ConcurrentRequests { get; set; } = 4;
        public long MaxResidentMiB { get; set; } = long.MaxValue;
        /// <summary>Optional additional check after activation. For example ground or spawn readiness.</summary>
        public Func<WorldArea, SceneLease, bool>? Ready { get; set; }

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

    public enum AreaState { Waiting, Active, Grace, Held, NotReady, Failed, BudgetExceeded }
    public enum TransferStatus { Arrived, Superseded, NotReady, BudgetExceeded, Failed, Cancelled, Disposed }

    public sealed class AreaSnapshot
    {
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
        public SceneKey Key { get; }
        public AreaState State { get; }
        public int Observers { get; }
        public double RemainingSeconds { get; }
        public bool Visible { get; }
        public long? ScopeId { get; }
        public string? Error { get; }
    }

    public sealed class WorldSnapshot
    {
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
        public long Revision { get; }
        public int Observers { get; }
        public int Inspected { get; }
        public bool Busy { get; }
        public long? TransferId { get; }
        public IReadOnlyList<AreaSnapshot> Areas { get; }
        public string? LastError { get; }
    }

    public readonly struct TransferResult
    {
        public TransferStatus Status { get; }
        public long TransferId { get; }
        public Exception? Error { get; }
        public bool Arrived => Status == TransferStatus.Arrived;
        internal TransferResult(long id, TransferStatus status, Exception? error = null)
        {
            TransferId = id;
            Status = status;
            Error = error;
        }
    }
}
