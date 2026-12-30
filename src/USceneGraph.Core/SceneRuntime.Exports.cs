using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph
{
    public sealed partial class SceneLease : ISceneHandleOwner
    {
        /// <summary>この Run 取得に属する型付き参照を解決する。</summary>
        /// <typeparam name="T">公開時の契約型。</typeparam>
        /// <param name="reference">取得したシーン内の公開先。</param>
        /// <returns>この取得と公開元の両方が有効な間に値を参照できるハンドル。</returns>
        /// <exception cref="ArgumentException">別のシーンの公開先を指定した場合。</exception>
        public SceneHandle<T> Require<T>(SceneRef<T> reference) where T : class =>
            InstanceId.Key == reference.Key ? Require<T>(reference.ExportId) :
                throw new ArgumentException("The reference belongs to another scene.", nameof(reference));

        /// <summary>現在の起動が公開したオブジェクトを ID から解決する。</summary>
        /// <typeparam name="T">公開時の契約型。</typeparam>
        /// <param name="id">対象の公開 ID。</param>
        /// <returns>この取得に関連付いた公開物のハンドル。</returns>
        /// <exception cref="InvalidOperationException">有効な Run 取得がない場合。</exception>
        /// <exception cref="KeyNotFoundException">指定された契約と ID の公開物がない場合。</exception>
        public SceneHandle<T> Require<T>(string id) where T : class =>
            Owner.Runtime.ResolveLease<T>(this, id);
    }

    public sealed partial class SceneScope : ISceneHandleOwner
    {
        /// <summary>親を含めたスコープが開いている間だけ、借りた公開物を読み取れる。</summary>
        bool ISceneHandleOwner.IsValid => IsOpen;

        /// <summary>このスコープの終了時に解除する監視登録。シーンの要求件数には含めない。</summary>
        internal HashSet<SceneObserver>? Observers;

        /// <summary>稼働中の公開物を借りる。新たなロードや保持は発生しない。</summary>
        /// <typeparam name="T">公開時の契約型。</typeparam>
        /// <param name="reference">利用したい公開先。</param>
        /// <param name="handle">成功した場合に使用できる検査付きの参照。</param>
        /// <returns>現在有効な公開物があれば true。</returns>
        public bool TryResolve<T>(SceneRef<T> reference, out SceneHandle<T> handle) where T : class =>
            Runtime.TryBorrow(this, reference, out handle);

        /// <summary>公開物が利用可能になったときと失効したときに通知を受け取る。</summary>
        /// <typeparam name="T">監視する契約型。</typeparam>
        /// <param name="reference">監視するシーンと公開 ID。</param>
        /// <param name="available">利用可能な参照を受け取る処理。</param>
        /// <param name="lost">参照が失効したときの処理。</param>
        /// <returns>監視を解除する登録。監視だけではシーンを保持しない。</returns>
        public IDisposable Observe<T>(SceneRef<T> reference, Action<SceneHandle<T>> available, Action lost)
            where T : class
        {
            if (available == null) throw new ArgumentNullException(nameof(available));
            if (lost == null) throw new ArgumentNullException(nameof(lost));
            var observer = new SceneObserver<T>(this, reference, available, lost);
            Runtime.Subscribe(observer);
            return observer;
        }
    }

    public sealed partial class SceneRuntime
    {
        /// <summary>公開物の生存判定で例外が発生したことを診断に記録する。</summary>
        internal void LivenessFailed(SceneInstanceId id, Exception error) =>
            Trace(SceneEventKind.CallbackFailed, id, ScenePhase.Active, error: error);

        /// <summary>設定されたホストの同期コンテキストから公開物を参照しているか調べる。</summary>
        internal void CheckAccess()
        {
            if (_context != null && SynchronizationContext.Current != _context)
                throw new InvalidOperationException("Read exports on the configured host context.");
        }

        /// <summary>起動中に限り、一つの ID に一つの公開物を登録する。</summary>
        internal void Stage(SceneActivation activation, SceneExport candidate)
        {
            lock (_gate)
            {
                var node = _nodes[activation.InstanceId.Key];
                if (node.Activation != activation || !activation.Staging || _blocked.Contains(node))
                    throw new InvalidOperationException("Exports may only be staged during activation.");
                if (!activation.Exports.TryAdd(candidate.Id, candidate))
                    throw new InvalidOperationException($"Duplicate export '{candidate.Id}' in {activation.InstanceId}.");
            }
        }

        /// <summary>必須サービスの契約と公開物の生存を、外部への公開前に検証する。</summary>
        private void ValidateExports(SceneActivation activation)
        {
            SceneExport[] staged;
            lock (_gate)
            {
                activation.Staging = false;
                foreach (var service in _catalog.ProvidedBy(activation.InstanceId.Key))
                {
                    if (!activation.Exports.TryGetValue(service.ExportId, out var provided) ||
                        provided.Contract.FullName != service.Contract || !provided.Required)
                        throw new InvalidOperationException("USG007 Missing required service: " + service.Name +
                            " (" + service.ExportId + " / " + service.Contract + ")");
                }
                staged = activation.Exports.Values.ToArray();
            }
            foreach (var export in staged)
            {
                if (export.Alive()) continue;
                if (export.Required) throw new InvalidOperationException("Missing required export: " + export.Id);
                lock (_gate)
                {
                    activation.Exports.Remove(export.Id);
                    export.Clear();
                }
            }
        }

        /// <summary>対象の起動から ID と契約型が一致する公開物を探す。</summary>
        private static SceneExport<T>? Lookup<T>(Node node, string id) where T : class
        {
            if (node.Phase == ScenePhase.Active && node.Activation != null &&
                node.Activation.Exports.TryGetValue(id, out var export))
                return export as SceneExport<T>;
            return null;
        }

        /// <summary>解決時に一度生存を確かめ、使用できなければキーと ID を含む例外を返す。</summary>
        private static SceneHandle<T> RequireLive<T>(SceneHandle<T> handle, SceneKey key, string id) where T : class
        {
            if (!handle.TryGet(out _))
                throw new KeyNotFoundException($"No active export {key}/{id} with contract {typeof(T).FullName}.");
            return handle;
        }

        /// <summary>稼働中の Run 取得と同じ期間だけ読み取れるハンドルを作る。</summary>
        internal SceneHandle<T> ResolveLease<T>(SceneLease lease, string id) where T : class
        {
            SceneHandle<T> handle = default;
            lock (_gate)
            {
                var node = _nodes[lease.InstanceId.Key];
                if (!lease.IsValid || lease.Mode != SceneMode.Run || node.Id != lease.InstanceId ||
                    node.ActivationId != lease.ActivationId || node.Leases?.Contains(lease) != true)
                    throw new InvalidOperationException("An active Run lease is required.");
                var export = Lookup<T>(node, id);
                if (export != null) handle = new SceneHandle<T>(export, lease);
            }
            return RequireLive(handle, lease.InstanceId.Key, id);
        }

        /// <summary>今回の起動で宣言した直接の依存先を解決し、設定に応じて読み取りを記録する。</summary>
        internal SceneHandle<T> Dependency<T>(SceneActivation activation, SceneKey key, string id) where T : class
        {
            SceneHandle<T> handle = default;
            lock (_gate)
            {
                var node = _nodes[activation.InstanceId.Key];
                if (node.Activation != activation || activation.Ended ||
                    !_nodes.TryGetValue(key, out var target) || target.Parents?.Contains(node) != true)
                    throw new InvalidOperationException("Only a direct dependency of this activation can be accessed.");
                var export = Lookup<T>(target, id);
                if (export != null) handle = new SceneHandle<T>(export, activation);
            }
            var live = RequireLive(handle, key, id);
            if (_trackDependencyReads)
            {
                lock (_gate)
                {
                    activation.Reads ??= new HashSet<(SceneKey, string, Type)>();
                    if (activation.Reads.Add((key, id, typeof(T)))) DiagnosticsChanged();
                }
            }
            return live;
        }

        /// <summary>所有者が有効な間だけ既存の公開物を借りる。新しい要求を追加しない。</summary>
        internal bool TryBorrow<T>(SceneScope owner, SceneRef<T> reference, out SceneHandle<T> handle)
            where T : class
        {
            handle = default;
            lock (_gate)
            {
                if (!owner.IsOpen || !_nodes.TryGetValue(reference.Key, out var node)) return false;
                var export = Lookup<T>(node, reference.ExportId);
                if (export == null) return false;
                handle = new SceneHandle<T>(export, owner);
            }
            return handle.TryGet(out _);
        }

        /// <summary>指定された公開を取り下げる。公開前に必須の値を失った場合は起動だけを失敗させ、既存の Hold を維持する。</summary>
        internal Task<bool> WithdrawAsync(SceneActivation activation, string id)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Missing export ID.", nameof(id));
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(() =>
            {
                var node = _nodes[activation.InstanceId.Key];
                if (node.Activation != activation ||
                    node.Phase is not (ScenePhase.Starting or ScenePhase.Active) ||
                    !activation.Exports.TryGetValue(id, out var export))
                {
                    completion.TrySetResult(false);
                    return;
                }
                if (node.Phase == ScenePhase.Starting)
                {
                    activation.Exports.Remove(id);
                    export.Clear();
                    if (export.Required)
                    {
                        var op = node.Work!;
                        op.StagingFailure ??= new InvalidOperationException("Lost required export: " + id);
                        CancelAfterUnlock(op);
                    }
                }
                else if (export.Required)
                    Invalidate(node, node.Phase, new InvalidOperationException("Lost required export: " + id));
                else
                {
                    activation.Exports.Remove(id);
                    Withdraw(node, export);
                }
                CompleteAfterUnlock(completion);
            });
            return completion.Task;
        }

        /// <summary>停止処理に先立って公開物を無効化し、監視者に消失を通知する。</summary>
        private void Unpublish(Node node)
        {
            if (node.Activation == null) return;
            var activation = node.Activation;
            activation.Staging = false;
            foreach (var export in activation.Exports.Values) Withdraw(node, export);
            activation.Exports.Clear();
        }

        /// <summary>起動に属する公開物と参照を終了し、次の起動に持ち越さない。</summary>
        private void EndActivation(Node node)
        {
            Unpublish(node);
            if (node.Activation != null) node.Activation.Ended = true;
            node.Activation = null;
        }
    }
}
