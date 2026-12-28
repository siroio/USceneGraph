using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace USceneGraph.Unity
{
    /// <summary>Publishes a local GameObject or Component under its exact contract, including interfaces.</summary>
    public sealed class SceneExports
    {
        private readonly SceneActivation _activation;
        private readonly Scene _scene;
        private readonly List<(string Id, Object Target)> _targets = new();

        internal SceneExports(SceneActivation activation, Scene scene)
        {
            _activation = activation;
            _scene = scene;
        }

        public void Publish<T>(string id, T target, bool required = false) where T : class
        {
            UnitySceneLoader.CheckThread();
            if (!(target is Object obj) || !BelongsToScene(obj))
                throw new ArgumentException("Expected a live GameObject or Component in " + _scene.path, nameof(target));

            _activation.Publish(id, target, required, value => value is Object current && BelongsToScene(current));
            _targets.Add((id, obj));
        }

        // Test the underlying Unity object, even when the public contract is an interface.
        private bool BelongsToScene(Object target) => target && target switch
        {
            GameObject go => go.scene == _scene,
            Component component => component.gameObject.scene == _scene,
            _ => false
        };

        internal void CheckTargets()
        {
            // Only inspect explicit exports. No scene-wide searches or allocations in a healthy frame.
            for (int i = _targets.Count - 1; i >= 0; i--)
            {
                var item = _targets[i];
                if (BelongsToScene(item.Target)) continue;
                _targets.RemoveAt(i);
                _ = _activation.WithdrawAsync(item.Id);
            }
        }
    }
}
