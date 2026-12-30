using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity
{
    /// <summary>一回の物理ロードと、同じ実体で繰り返す Run の開始・停止を Unity に反映する。</summary>
    internal sealed class UnitySceneInstance : ISceneInstance
    {
        /// <summary>配信元が管理するシーンの解放手段。標準ロードでは未設定。</summary>
        private ILocatedScene? _delivery;

        /// <summary>配信キーを使ってロードしたか。</summary>
        internal bool Located { get; }

        /// <summary>検証を通過した唯一のルート。</summary>
        private SceneEntry? _entry;

        /// <summary>ゲーム固有の初期化を担当する任意のコントローラー。</summary>
        private SceneController? _controller;

        /// <summary>現在の起動が持つ公開物と依存先。</summary>
        private SceneActivation? _activation;

        /// <summary>初期化を開始し、終了処理がまだ完了していないか。</summary>
        private bool _initialized;

        /// <summary>コンテンツを有効化し、停止処理がまだ完了していないか。</summary>
        private bool _activated;

        /// <summary>ルートの破損をすでに報告したか。</summary>
        private bool _faulted;

        /// <summary>対応する Unity の操作と登録を管理するローダー。</summary>
        internal UnitySceneLoader Loader { get; }

        /// <summary>同じシーンの再ロードを区別する実体 ID。</summary>
        internal SceneInstanceId Id { get; }

        /// <summary>ロード完了時に対応付けた Unity のシーン。</summary>
        internal Scene Scene { get; private set; }

        /// <summary>Unity の実体との対応が一度でも確定したか。</summary>
        internal bool WasBound { get; private set; }

        /// <summary>所有者の指示でアンロード中か。外部からの消失と区別する。</summary>
        internal bool Releasing { get; private set; }

        /// <summary>この世代に対応付けられ、現在もロードされているか。</summary>
        internal bool IsLoaded => WasBound && UnitySceneLoader.Owns(this) && Scene.isLoaded;

        /// <summary>物理ロードを追跡するための世代と配信方式を記録する。</summary>
        internal UnitySceneInstance(UnitySceneLoader loader, SceneInstanceId id, bool located)
        {
            Located = located;
            Loader = loader;
            Id = id;
        }

        /// <summary>完了した Unity 側の実体と、必要なら配信元のハンドルを受け取る。</summary>
        internal void Bind(Scene scene, ILocatedScene? delivery)
        {
            _delivery = delivery;
            Scene = scene;
            WasBound = true;
        }

        /// <summary>登録後に配信パスとルート構造を検証する。異なる資産が届いた場合も後始末できるよう実体は先に記録する。</summary>
        public void Validate()
        {
            UnitySceneLoader.CheckThread();
            if (!IsLoaded) throw new InvalidOperationException("Lost scene " + Id);
            if (Located && Scene.path != Loader.AssetPath(Id.Key))
                throw new InvalidOperationException("Addressables returned a different asset for " + Id + ": " + Scene.path);
            using var pool = ListPool<GameObject>.Get(out var roots);
            int count = Scene.rootCount;
            if (roots.Capacity <= count) roots.Capacity = count + 1;
            Scene.GetRootGameObjects(roots);
            if (roots.Count != 1 || !roots[0].TryGetComponent<SceneEntry>(out var entry))
                throw new InvalidOperationException("Expected one SceneEntry root in " + Scene.path);
            _controller = entry.Bind(this);
            _entry = entry;
        }

        /// <summary>外部アンロード時の通知を先に処理できるよう一度処理を譲り、残っている実体だけを再検査する。</summary>
        internal async Task CheckAfterDisableAsync()
        {
            await Task.Yield();
            if (!Loader.SessionEnded && IsLoaded) CheckIntegrity();
        }

        /// <summary>ルート、コンテンツの有効状態、コントローラーを点検し、異常は最初の一度だけ通知する。</summary>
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

        /// <summary>公開物の準備、初期化、コンテンツの有効化、起動の順で Run を開始する。</summary>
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

        /// <summary>停止、コンテンツの無効化、終了の順に進める。再試行時は完了した段階を繰り返さない。</summary>
        public async Task DeactivateAsync(CancellationToken cleanup)
        {
            if (Loader.SessionEnded) return;
            UnitySceneLoader.CheckThread();
            if (!IsLoaded || !_entry) return;
            _entry!.StopMonitoring();

            if (_activated && _controller)
                await _controller!.DeactivateAsync(_activation!, cleanup);
            _activated = false;
            if (_entry && _entry.ContentRoot) _entry.ContentRoot.SetActive(false);
            if (_initialized && _controller)
                await _controller!.TerminateAsync(_activation!, cleanup);
            _initialized = false;
            _activation = null;
        }

        /// <summary>最後の一シーンを残し、所有権を確認できた世代だけを配信方式に合わせて解放する。</summary>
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
