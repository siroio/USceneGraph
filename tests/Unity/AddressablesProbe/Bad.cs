// Copied only into the disposable project during the negative Unity compiler test.
using UnityEngine.AddressableAssets;

internal static class DirectDelivery
{
    public static void Load(string runtimeKey)
    {
        const string alias = "world East";
        Addressables.LoadSceneAsync(alias);
        Addressables.LoadSceneAsync("__PACK_EAST_GUID__");
        Addressables.LoadSceneAsync("another project");
        Addressables.LoadSceneAsync(runtimeKey);
    }
}
