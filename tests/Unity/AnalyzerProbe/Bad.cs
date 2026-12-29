// Compiled only in the disposable negative-test project.
using System.Threading.Tasks;
using UnityEngine.SceneManagement;
using USceneGraph;

internal sealed class NegativeRules
{
    [SceneLifecycle]
    internal async Task Hook(SceneScope scope)
    {
        await scope.AcquireAsync("A", SceneMode.Run, "probe");
    }

    internal async Task Discarded(SceneScope scope)
    {
        await scope.AcquireAsync("B", SceneMode.Hold, "discarded");
    }

    internal void Direct() => SceneManager.LoadSceneAsync("Assets/Scenes/Terrain.unity");
}
