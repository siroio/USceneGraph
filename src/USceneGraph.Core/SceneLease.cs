using System;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph
{
    /// <summary>One claim on one generation. Returning this claim never returns another owner's claim.</summary>
    public sealed partial class SceneLease : IAsyncDisposable
    {
        internal readonly CancellationTokenSource Source = new();
        internal readonly TaskCompletionSource<bool> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _returned;

        internal SceneLease(SceneScope owner, SceneInstanceId instanceId, long request, long lease,
            long activation, SceneMode mode, string reason)
        {
            Owner = owner;
            InstanceId = instanceId;
            RequestId = request;
            LeaseId = lease;
            ActivationId = activation;
            Mode = mode;
            Reason = reason;
            Lifetime = Source.Token;
        }

        public SceneScope Owner { get; }
        public SceneInstanceId InstanceId { get; }
        public long RequestId { get; }
        public long LeaseId { get; }
        public long ActivationId { get; }
        public SceneMode Mode { get; }
        public string Reason { get; }
        public CancellationToken Lifetime { get; }
        public SceneOperationException? Loss { get; internal set; }
        public bool IsValid => Volatile.Read(ref _returned) == 0 && Owner.IsOpen;

        internal bool Invalidate() => Interlocked.Exchange(ref _returned, 1) == 0;

        public ValueTask DisposeAsync()
        {
            Owner.Runtime.EnsureOutsideHook();
            if (Invalidate()) Owner.Runtime.Release(this);
            return new ValueTask(Completion.Task);
        }
    }
}
