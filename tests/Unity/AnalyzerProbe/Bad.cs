// Compiled only in the disposable negative-test project.
using System.Threading.Tasks;
using UnityEngine.SceneManagement;
using USceneGraph;
using USceneGraph.Multiplayer;

internal sealed class NegativeRules
{
    [SceneLifecycle]
    internal async Task Blocked(SceneTimeline timeline, SceneConnections<ulong, string> players)
    {
        await timeline.ConfirmThroughAsync(9);
        await players.LeaveAsync(4);
        await timeline.DisposeAsync();
    }

    [SceneLifecycle]
    internal async Task Hook(SceneScope scope)
    {
        await scope.AcquireAsync("A", SceneMode.Run, "probe");
        var run = await scope.RunAsync("A");
        var hold = await scope.HoldAsync("A", "hook");
    }

    internal async Task Discarded(SceneScope scope)
    {
        await scope.AcquireAsync("B", SceneMode.Hold, "discarded");
        await scope.HoldAsync("B");
        _ = await scope.RunAsync("B", "discarded");
    }

    internal void Direct() => SceneManager.LoadSceneAsync("Assets/Scenes/Terrain.unity");
}
