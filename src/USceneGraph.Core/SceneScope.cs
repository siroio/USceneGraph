using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph
{
    /// <summary>Owns requests and leases. Closing a scope also closes its descendants.</summary>
    public sealed partial class SceneScope : IAsyncDisposable
    {
        internal readonly SceneRuntime Runtime;
        internal readonly CancellationTokenSource End = new();
        internal readonly SceneScope? Parent;
        internal readonly HashSet<SceneScope> Children = new();
        internal readonly HashSet<SceneLease> Leases = new();
        internal readonly TaskCompletionSource<bool> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly HashSet<SceneRuntime.Request> Waiting = new();
        internal readonly List<SceneOperationException> Failures = new();
        internal bool Closing;
        internal int Returning;
        internal bool Releasing;
        internal bool Closed;
        private int _closed;

        internal SceneScope(SceneRuntime runtime, SceneScope? parent, string name, long id)
        {
            Runtime = runtime;
            Lifetime = End.Token;
            Parent = parent;
            Path = parent == null ? name : parent.Path + "/" + name;
            ScopeId = id;
        }

        /// <summary>Signalled as closing begins, before awaiting children or physical unload.</summary>
        public CancellationToken Lifetime { get; }
        public string Path { get; }
        public long ScopeId { get; }
        public Guid RuntimeId => Runtime.RuntimeId;
        public bool IsOpen
        {
            get
            {
                for (SceneScope? owner = this; owner != null; owner = owner.Parent)
                    if (Volatile.Read(ref owner._closed) != 0) return false;
                return true;
            }
        }

        public SceneScope CreateChild(string name) => Runtime.CreateChild(this, name);

        public Task<SceneLease> AcquireAsync(SceneKey key, SceneMode mode, string reason,
            CancellationToken token = default) => Runtime.AcquireAsync(this, key, mode, reason, token);

        internal bool Invalidate() => Interlocked.Exchange(ref _closed, 1) == 0;

        public ValueTask DisposeAsync()
        {
            Runtime.EnsureOutsideHook();
            if (Invalidate()) Runtime.Close(this);
            return new ValueTask(Completion.Task);
        }
    }
}
