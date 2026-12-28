using System.Collections.Concurrent;

namespace USceneGraph.Core.Tests;

internal sealed class Gate : IDisposable
{
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Entered => _entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    public Task Wait()
    {
        _entered.TrySetResult();
        return _release.Task;
    }
    public void Open() => _release.TrySetResult();
    public void Dispose() => Open();
}

internal sealed class TestLoader : ISceneLoader
{
    public static readonly SceneCatalog Towns = new([
        new("Terrain"), new("A", "Terrain"), new("B", "Terrain"),
        new("Audio"), new("Game", "A", "B")]);

    public readonly ConcurrentQueue<(SceneInstanceId Id, ScenePhase Phase)> Calls = new();
    public Func<SceneLoadRequest, CancellationToken, Task>? Loading { get; set; }
    public Action<SceneInstanceId>? Validate { get; set; }
    public Func<SceneActivation, CancellationToken, Task>? Starting { get; set; }
    public Func<SceneInstanceId, CancellationToken, Task>? Stopping { get; set; }
    public Func<SceneInstanceId, CancellationToken, Task>? Unloading { get; set; }

    public SceneRuntime Create(SceneRuntimeOptions? options = null) => new(Towns, this, options);

    public int Count(SceneKey key, ScenePhase phase = ScenePhase.Loading) =>
        Calls.Count(c => c.Id.Key == key && c.Phase == phase);

    public async Task<ISceneInstance> LoadAsync(SceneLoadRequest request, CancellationToken token)
    {
        Calls.Enqueue((request.InstanceId, ScenePhase.Loading));
        if (Loading != null) await Loading(request, token);
        return new Instance(this, request.InstanceId);
    }

    private sealed class Instance(TestLoader loader, SceneInstanceId id) : ISceneInstance
    {
        public void Validate() => loader.Validate?.Invoke(id);

        public Task ActivateAsync(SceneActivation activation, CancellationToken lifetime)
        {
            loader.Calls.Enqueue((id, ScenePhase.Starting));
            return loader.Starting?.Invoke(activation, lifetime) ?? Task.CompletedTask;
        }

        public Task DeactivateAsync(CancellationToken cleanup)
        {
            loader.Calls.Enqueue((id, ScenePhase.Stopping));
            return loader.Stopping?.Invoke(id, cleanup) ?? Task.CompletedTask;
        }

        public Task UnloadAsync(CancellationToken cleanup)
        {
            loader.Calls.Enqueue((id, ScenePhase.Unloading));
            return loader.Unloading?.Invoke(id, cleanup) ?? Task.CompletedTask;
        }
    }
}
