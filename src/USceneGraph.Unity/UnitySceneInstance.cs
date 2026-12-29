using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity
{
    internal sealed class UnitySceneInstance : ISceneInstance
    {
        private ILocatedScene? _delivery;
        internal bool Located { get; }
        private SceneEntry? _entry;
        private SceneController? _controller;
        private SceneActivation? _activation;
        private bool _initialized;
        private bool _activated;
        private bool _faulted;

        internal UnitySceneLoader Loader { get; }
        internal SceneInstanceId Id { get; }
        internal Scene Scene { get; private set; }
        internal bool WasBound { get; private set; }
        internal bool Releasing { get; private set; }
        internal bool IsLoaded => WasBound && UnitySceneLoader.Owns(this) && Scene.isLoaded;

        internal UnitySceneInstance(UnitySceneLoader loader, SceneInstanceId id, bool located)
        {
            Located = located;
            Loader = loader;
            Id = id;
        }

        internal void Bind(Scene scene, ILocatedScene? delivery)
        {
            _delivery = delivery;
            Scene = scene;
            WasBound = true;
        }

        public void Validate()
        {
            UnitySceneLoader.CheckThread();
            if (!IsLoaded) throw new InvalidOperationException("Lost scene " + Id);
            // Validate after binding so the runtime can roll back even a mismatched delivery.
            if (Located && Scene.path != Loader.AssetPath(Id.Key))
                throw new InvalidOperationException("Addressables returned a different asset for " + Id + ": " + Scene.path);
            var roots = Scene.GetRootGameObjects();
            if (roots.Length != 1 || !roots[0].TryGetComponent<SceneEntry>(out var entry))
                throw new InvalidOperationException("Expected one SceneEntry root in " + Scene.path);
            _controller = entry.Bind(this);
            _entry = entry;
        }

        internal async Task CheckAfterDisableAsync()
        {
            // An external unload also disables the entry. Give sceneUnloaded the first
            // chance to report disappearance before treating this as a damaged live scene.
            await Task.Yield();
            if (!Loader.SessionEnded && IsLoaded) CheckIntegrity();
        }

        internal bool CheckIntegrity()
        {
            if (_faulted) return false;
            if (_entry && _entry!.isActiveAndEnabled && _entry.ContentRoot &&
                _entry.ContentRoot.activeSelf == _activated &&
                (_controller is null || (_controller && _controller.isActiveAndEnabled))) return true;
            if (!Releasing && IsLoaded)
            {
                _faulted = true;
                Loader.ReportFault(Id, new InvalidOperationException("Invalid SceneEntry, content state or controller in " + Id));
            }
            return false;
        }

        public async Task ActivateAsync(SceneActivation activation, CancellationToken lifetime)
        {
            UnitySceneLoader.CheckThread();
            lifetime.ThrowIfCancellationRequested();
            if (!IsLoaded || !CheckIntegrity()) throw new InvalidOperationException("Missing scene entry for " + Id);

            _activation = activation;
            _entry!.Stage(activation, _controller);
            if (_controller)
            {
                _initialized = true;
                await _controller!.InitializeAsync(activation, lifetime);
            }

            lifetime.ThrowIfCancellationRequested();
            _entry.ContentRoot.SetActive(true);
            _activated = true;
            if (_controller) await _controller!.ActivateAsync(activation, lifetime);
            lifetime.ThrowIfCancellationRequested();
            if (!IsLoaded || !CheckIntegrity() || !_entry.ContentRoot.activeInHierarchy)
                throw new InvalidOperationException("Content lost while starting " + Id);
        }

        public async Task DeactivateAsync(CancellationToken cleanup)
        {
            if (Loader.SessionEnded) return;
            UnitySceneLoader.CheckThread();
            if (!IsLoaded || !_entry) return;
            _entry!.StopMonitoring();

            // Mark attempts before entering user code. A retry resumes at the first unfinished step.
            if (_activated && _controller)
                await _controller!.DeactivateAsync(_activation!, cleanup);
            _activated = false;
            if (_entry && _entry.ContentRoot) _entry.ContentRoot.SetActive(false);
            if (_initialized && _controller)
                await _controller!.TerminateAsync(_activation!, cleanup);
            _initialized = false;
            _activation = null;
        }

        public async Task UnloadAsync(CancellationToken cleanup)
        {
            if (Loader.SessionEnded) return;
            UnitySceneLoader.CheckThread();
            if (!UnitySceneLoader.Owns(this)) return;
            cleanup.ThrowIfCancellationRequested();
            if (SceneManager.loadedSceneCount <= 1)
                throw new InvalidOperationException("Cannot unload the last loaded scene. Restore Bootstrap before retrying " + Id);
            Releasing = true;
            try
            {
                if (_delivery != null) await _delivery.UnloadAsync();
                else await UnitySceneLoader.WaitAsync(SceneManager.UnloadSceneAsync(Scene));
                if (IsLoaded) throw new InvalidOperationException("Unity did not remove " + Id);
                UnitySceneLoader.Forget(this);
            }
            finally { Releasing = false; }
        }
    }
}
