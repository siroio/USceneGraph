using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using USceneGraph.Streaming;

namespace USceneGraph.Unity
{
    /// <summary>Put on the bootstrap scene. A disabled component drops only its own stream demands.</summary>
    [DisallowMultipleComponent]
    public sealed class WorldObservers : MonoBehaviour
    {
        [SerializeField] private WorldMapAsset? map;
        [SerializeField] private Transform[] observers = Array.Empty<Transform>();
        private readonly List<WorldPoint> _points = new();
        public WorldStream? Stream { get; private set; }

        public WorldStream Bind(UnitySceneHost host, Func<WorldArea, SceneLease, bool>? ready = null)
        {
            if (!map) throw new InvalidOperationException("Assign a world map.");
            if (Stream != null) throw new InvalidOperationException("Unbind the previous world first.");
            var options = map!.Options();
            options.Ready = ready;
            return Stream = host.StartWorld(map.Build(), options);
        }

        public void Configure(WorldMapAsset world, params Transform[] points)
        {
            if (Stream != null) throw new InvalidOperationException("Unbind the previous world first.");
            map = world;
            observers = (Transform[])points.Clone();
        }

        public Task SampleAsync()
        {
            if (Stream == null) throw new InvalidOperationException("Bind a scene host first.");
            _points.Clear();
            foreach (var observer in observers)
            {
                if (observer) _points.Add(WorldMapAsset.Point(observer.position));
                else throw new InvalidOperationException("Missing observer. Rebind the observer list before streaming.");
            }
            return Stream.UpdateAsync(_points, Time.unscaledTimeAsDouble);
        }

        public async Task<TransferResult> TransferAsync(int index, Vector3 destination, float safetyRadius,
            Func<Vector3, CancellationToken, Task<bool>>? check = null, CancellationToken token = default)
        {
            if (Stream == null) throw new InvalidOperationException("Bind a scene host first.");
            var observer = observers[index];
            var stream = Stream;
            return await stream.TransferAsync(index, WorldMapAsset.Point(destination), safetyRadius,
                _ =>
                {
                    if (!observer || !this || !isActiveAndEnabled || Stream != stream) return false;
                    observer.position = destination;
                    return true;
                }, check == null ? null : (_, ct) => check(destination, ct), token);
        }

        public async Task UnbindAsync()
        {
            var stream = Stream;
            Stream = null;
            if (stream != null) await stream.DisposeAsync();
        }

        private void LateUpdate()
        {
            if (Stream == null) return;
            try { _ = SampleAsync(); }
            catch (ObjectDisposedException) { Stream = null; }
            catch (Exception error)
            {
                Debug.LogException(error, this);
                enabled = false;
            }
        }

        private void OnDisable()
        {
            try { _ = Stream?.UpdateAsync(Array.Empty<WorldPoint>(), Time.unscaledTimeAsDouble); }
            catch (ObjectDisposedException) { Stream = null; }
        }

        private void OnDestroy() => _ = UnbindAsync();
    }
}
