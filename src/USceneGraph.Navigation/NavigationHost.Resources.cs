using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    public sealed partial class NavigationHost
    {
        private enum Interest { Auto, Pin, View }

        private sealed class Prepared
        {
            internal readonly ScreenDefinition Screen;
            internal readonly CancellationTokenSource Lifetime;
            internal readonly TaskCompletionSource<bool> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly Stopwatch Watch = Stopwatch.StartNew();
            internal ScreenResource? Data;
            internal bool Auto, Consumed, Retiring;
            internal int Pins, Users, Distance = -1;

            internal Prepared(ScreenDefinition screen, CancellationToken lifetime)
            {
                Screen = screen;
                Lifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            }

            internal ScreenResourceInfo Info(Exception? error = null) => new(Screen,
                error != null ? ScreenResourceState.Failed : !Ready.Task.IsCompleted ? ScreenResourceState.Loading :
                Consumed ? ScreenResourceState.Consumed : ScreenResourceState.Ready,
                Pins, Distance, Auto, Watch.Elapsed, error?.GetType().Name);
        }

        private readonly OperationWaitGraph _preparationWaits = new();
        private readonly AsyncLocal<Prepared?> _preparing = new();
        private readonly AsyncLocal<Prepared?> _disposing = new();
        private bool Preparing => _preparing.Value?.Ready.Task.IsCompleted == false;
        private readonly Dictionary<ScreenDefinition, Prepared> _resources = new();
        private readonly Dictionary<ScreenDefinition, ScreenResourceInfo> _resourceErrors = new();
        private readonly HashSet<NavigationPin> _pins = new();
        private readonly HashSet<Prepared> _draining = new();
        private TaskCompletionSource<bool>? _drained;
        private readonly int _adjacentDepth;
        private int _resourceStarts, _resourceHits;

        private ScreenResourceInfo[] ResourceSnapshot() =>
            _resources.Values.Select(item => item.Info()).Concat(_resourceErrors.Values)
                .OrderBy(item => item.Screen, StringComparer.Ordinal).ToArray();

        private long DataSize(ScreenDefinition? extra = null)
        {
            lock (_gate)
            {
                long size = 0;
                foreach (var item in _resources.Values) size += item.Screen.Preparation?.EstimatedMiB ?? 0;
                foreach (var item in _draining) size += item.Screen.Preparation?.EstimatedMiB ?? 0;
                if (extra != null && !_resources.ContainsKey(extra)) size += extra.Preparation?.EstimatedMiB ?? 0;
                return size;
            }
        }

        private long ResidentSize()
        {
            long scenes = _runtime.Catalog.EstimatedSize(_runtime.ResidentKeys());
            return scenes == long.MaxValue ? scenes : scenes + DataSize();
        }

        private Prepared? Retain(ScreenDefinition screen, Interest why)
        {
            if (screen.Preparation == null && why != Interest.Pin) return null;
            Prepared item;
            bool create;
            lock (_gate)
            {
                if (_stopping) throw new OperationCanceledException();
                create = !_resources.TryGetValue(screen, out item!);
                if (create)
                {
                    item = new Prepared(screen, _scope.Lifetime);
                    _resources.Add(screen, item);
                    _resourceErrors.Remove(screen);
                    if (screen.Preparation != null) _resourceStarts++;
                }
                if (why == Interest.Pin) item.Pins++;
                if (why == Interest.Auto) item.Auto = true;
                if (why == Interest.View) item.Users++;
            }
            if (create) _ = PrepareResourceAsync(item);
            return item;
        }

        private async Task PrepareResourceAsync(Prepared item)
        {
            var caller = _preparing.Value;
            _preparing.Value = item;
            try
            {
                if (item.Screen.Preparation != null)
                {
                    using var priority = item.Auto || item.Pins > 0 ? _beginLoading?.Invoke(NavigationLoad.Speculative) : null;
                    item.Data = item.Screen.Preparation.Create() ?? throw new InvalidOperationException("Null screen resource.");
                    await item.Data.LoadAsync(item.Lifetime.Token);
                }
                item.Watch.Stop();
                item.Ready.TrySetResult(true);
            }
            catch (Exception error)
            {
                item.Watch.Stop();
                lock (_gate)
                {
                    if (!item.Retiring)
                    {
                        _resourceErrors[item.Screen] = item.Info(error);
                        _resources.Remove(item.Screen);
                    }
                }
                item.Ready.TrySetException(error);
                _ = item.Ready.Task.Exception;
                await RelinquishAsync(item, Interest.Auto);
            }
            finally { _preparing.Value = caller; }
        }

        private async Task AwaitReadyAsync(Prepared item, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var ready = item.Ready.Task;
            if (!ready.IsCompleted)
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, item.Lifetime.Token);
                var timer = Task.Delay(_timeout, stop.Token);
                await Task.WhenAny(ready, timer);
                token.ThrowIfCancellationRequested();
                if (!ready.IsCompleted)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    throw new TimeoutException("Preparation timed out: " + item.Screen.Id);
                }
                Cancel(stop);
            }
            await ready;
        }

        private async Task RelinquishAsync(Prepared item, Interest why)
        {
            lock (_gate)
            {
                if (why == Interest.Auto) item.Auto = false;
                if (why == Interest.View) item.Users--;
                if (why == Interest.Pin) item.Pins--;
                if (item.Auto || item.Users > 0 || item.Pins > 0 || item.Retiring) return;
                item.Retiring = true;
                if (_resources.TryGetValue(item.Screen, out var current) && current == item) _resources.Remove(item.Screen);
                _draining.Add(item);
                _drained ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            Cancel(item.Lifetime);
            var cleanup = DisposeResourceAsync(item);
            // A loader that ignores cancellation still owns its data until it actually returns.
            if (item.Ready.Task.IsCompleted && await WithinDeadline(cleanup)) await cleanup;
        }

        private async Task DisposeResourceAsync(Prepared item)
        {
            var caller = _disposing.Value;
            _disposing.Value = item;
            try
            {
                try { await item.Ready.Task; }
                catch (Exception) { /* The failure is already visible to adopters and in Inspect. */ }
                if (item.Data != null) await item.Data.DisposeAsync();
            }
            catch (Exception error)
            {
                lock (_gate)
                    if (!_resources.ContainsKey(item.Screen)) _resourceErrors[item.Screen] = item.Info(error);
            }
            finally
            {
                _disposing.Value = caller;
                item.Lifetime.Dispose();
                lock (_gate)
                {
                    _draining.Remove(item);
                    if (_draining.Count == 0)
                    {
                        _drained?.TrySetResult(true);
                        _drained = null;
                    }
                }
            }
        }

        /// <summary>Explicit pins are independent of automatic depth. Dispose the pin, not the shared data.</summary>
        public async Task<NavigationPin> PreloadAsync(ScreenDefinition screen, CancellationToken token = default)
        {
            _runtime.EnsureOutsideHook();
            if (!Map.Contains(screen)) throw new ArgumentException("Unknown screen.", nameof(screen));
            token.ThrowIfCancellationRequested();
            if (_budget != long.MaxValue && !Fits(screen))
                throw new InvalidOperationException("The explicit preload exceeds MaxResidentMiB.");
            // Register the edge before invoking a possibly synchronous factory. This covers
            // mutual waits between two concurrent top-level preparations as well as recursion.
            using var dependency = Preparing
                ? _preparationWaits.Enter("Prepare/" + _preparing.Value!.Screen.Id, "Prepare/" + screen.Id) : null;
            var item = Retain(screen, Interest.Pin)!;
            NavigationPin? pin = null;
            try
            {
                lock (_gate)
                {
                    if (_stopping) throw new ObjectDisposedException(nameof(NavigationHost));
                    pin = new NavigationPin(_scope.CreateChild("Pinned-" + screen.Id), p => ClosePinAsync(p, item));
                    _pins.Add(pin);
                }
                using var priority = _beginLoading?.Invoke(NavigationLoad.Speculative);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, pin.Scope.Lifetime);
                foreach (var key in screen.Required)
                    pin.Leases.Add(await pin.Scope.AcquireAsync(key, SceneMode.Hold, "Pinned UI " + screen.Id, linked.Token));
                await AwaitReadyAsync(item, linked.Token);
                foreach (var lease in pin.Leases) pin.Observe(lease);
                if (!pin.IsValid) throw new OperationCanceledException();
                return pin;
            }
            catch
            {
                if (pin == null) await RelinquishAsync(item, Interest.Pin);
                else await pin.DisposeAsync();
                throw;
            }
        }

        private async Task ClosePinAsync(NavigationPin pin, Prepared item)
        {
            lock (_gate) _pins.Remove(pin);
            try { await pin.Scope.DisposeAsync(); }
            finally { await RelinquishAsync(item, Interest.Pin); }
        }

        private async Task ClosePinsAsync()
        {
            NavigationPin[] pins;
            lock (_gate) pins = _pins.ToArray();
            foreach (var pin in pins) await pin.DisposeAsync();
        }

        private Prepared[] PreparedItems()
        {
            lock (_gate) return _resources.Values.ToArray();
        }

        private void MarkConsumed(Slot slot)
        {
            var item = slot.Resource;
            if (item == null) return;
            if (!item.Consumed && (item.Auto || item.Pins > 0)) _resourceHits++;
            item.Consumed = true;
        }
    }
}
