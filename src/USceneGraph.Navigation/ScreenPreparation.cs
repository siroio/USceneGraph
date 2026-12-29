using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    /// <summary>Data shared by a definition, never a view, a session-specific selection or an active object.</summary>
    public abstract class ScreenResource : IAsyncDisposable
    {
        public abstract Task LoadAsync(CancellationToken lifetime);
        public abstract ValueTask DisposeAsync();
    }

    public sealed class ScreenPreparation
    {
        public int EstimatedMiB { get; }
        public Func<ScreenResource> Create { get; }
        public ScreenPreparation(int estimatedMiB, Func<ScreenResource> create)
        {
            if (estimatedMiB <= 0) throw new ArgumentOutOfRangeException(nameof(estimatedMiB));
            EstimatedMiB = estimatedMiB;
            Create = create ?? throw new ArgumentNullException(nameof(create));
        }
    }

    public enum ScreenResourceState { Loading, Ready, Consumed, Failed }

    public readonly struct ScreenResourceInfo
    {
        public string Screen { get; }
        public ScreenResourceState State { get; }
        public int Pins { get; }
        public int Distance { get; }
        public bool Automatic { get; }
        public int EstimatedMiB { get; }
        public TimeSpan Duration { get; }
        public string? Error { get; }

        internal ScreenResourceInfo(ScreenDefinition screen, ScreenResourceState state, int pins, int distance,
            bool automatic, TimeSpan duration, string? error = null)
        {
            Screen = screen.Id;
            State = state;
            Pins = pins;
            Distance = distance;
            Automatic = automatic;
            EstimatedMiB = screen.Preparation?.EstimatedMiB ?? 0;
            Duration = duration;
            Error = error;
        }
    }

    /// <summary>Independent explicit owner of Hold leases and optional prepared data.</summary>
    public sealed class NavigationPin : IAsyncDisposable
    {
        private readonly Func<NavigationPin, Task> _release;
        private readonly TaskCompletionSource<bool> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _closing;
        internal readonly SceneScope Scope;
        internal readonly List<SceneLease> Leases = new();
        private readonly List<CancellationTokenRegistration> _listeners = new();

        internal void Observe(SceneLease lease)
        {
            var registration = lease.Lifetime.Register(() => { _ = ReleaseLostAsync(); });
            lock (_listeners)
            {
                if (_closing == 0) _listeners.Add(registration);
                else registration.Dispose();
            }
        }

        private async Task ReleaseLostAsync()
        {
            // Lease invalidation is raised inside owner cleanup. Leave its callback before disposing.
            await Task.Yield();
            await DisposeAsync();
        }

        internal NavigationPin(SceneScope scope, Func<NavigationPin, Task> release)
        {
            Scope = scope;
            _release = release;
        }

        public bool IsValid
        {
            get
            {
                if (Volatile.Read(ref _closing) != 0 || !Scope.IsOpen) return false;
                foreach (var lease in Leases) if (!lease.IsValid) return false;
                return true;
            }
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _closing, 1) == 0) _ = CloseAsync();
            return new ValueTask(_done.Task);
        }

        private async Task CloseAsync()
        {
            lock (_listeners)
                foreach (var registration in _listeners) registration.Dispose();
            try { await _release(this); _done.TrySetResult(true); }
            catch (Exception error) { _done.TrySetException(error); }
        }
    }
}
