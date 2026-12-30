using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph
{
    public sealed partial class SceneRuntime
    {
        /// <summary>ライフサイクル処理の実行中だけ待機の制約を共有する目印。</summary>
        private sealed class Hook
        {
            /// <summary>この非同期呼び出しの連鎖でホストの処理が進行中か。</summary>
            internal volatile bool Running = true;
        }

        /// <summary>同時に進む他の UI やワールドの処理に影響しないよう、待機の制約を非同期の実行経路に限定する。</summary>
        private readonly AsyncLocal<Hook?> _hook = new();

        /// <summary>自身の操作の完了に依存する取得や待機をライフサイクル内から開始させない。</summary>
        internal void EnsureOutsideHook()
        {
            if (_hook.Value?.Running == true)
                throw new InvalidOperationException("USG004: A lifecycle hook cannot wait on the scene runtime.");
        }

        /// <summary>一回の物理操作について、対象の世代、期限、中止手段と終了時に必要な情報をまとめる。</summary>
        private sealed class Operation
        {
            /// <summary>期限を過ぎた場合も元のキューへ通知するための実行環境。</summary>
            internal readonly SceneRuntime Runtime;

            /// <summary>操作の対象。完了時に操作番号と世代を再確認する。</summary>
            internal readonly Node Target;

            /// <summary>ロードが返した実体。検証が終わるまでノードの実体とは分けておく。</summary>
            internal ISceneInstance? Loaded;

            /// <summary>ホストの実行または実体の検証で発生したエラー。</summary>
            internal Exception? Failure;

            /// <summary>診断履歴と結び付ける操作番号。</summary>
            internal readonly long Id;

            /// <summary>操作の所要時間を計測する開始時点。</summary>
            private readonly long _start = Stopwatch.GetTimestamp();

            /// <summary>開始時点からの経過時間。</summary>
            internal TimeSpan Elapsed => TimeSpan.FromSeconds(
                (Stopwatch.GetTimestamp() - _start) / (double)Stopwatch.Frequency);

            /// <summary>操作を発行した時点の物理世代。</summary>
            internal readonly SceneInstanceId InstanceId;

            /// <summary>依頼したロード、起動、停止またはアンロードの段階。</summary>
            internal readonly ScenePhase Phase;

            /// <summary>ホストに中止を知らせるキャンセル元。起動後は稼働期間に引き継ぐ。</summary>
            internal readonly CancellationTokenSource Source = new();

            /// <summary>この操作が開始または終了する起動の情報。</summary>
            internal readonly SceneActivation? Activation;

            /// <summary>締め切りと中止後の猶予を監視するタイマー。</summary>
            internal Timer? Timer;

            /// <summary>締め切りの超過時に最初に記録した例外。</summary>
            internal TimeoutException? Timeout;

            /// <summary>公開前の値の消失など、起動を取り消す直接の原因。</summary>
            internal Exception? StagingFailure;

            /// <summary>操作番号と世代を固定し、起動または停止に使う情報をそろえる。</summary>
            internal Operation(SceneRuntime runtime, Node node, long id, ScenePhase phase)
            {
                Runtime = runtime;
                Target = node;
                Id = id;
                InstanceId = node.Id;
                Phase = phase;
                if (phase == ScenePhase.Starting)
                    node.Activation = Activation = new SceneActivation(runtime, node.Id, ++node.ActivationId);
                else if (phase == ScenePhase.Stopping)
                    Activation = node.Activation;
            }
        }

        /// <summary>実行する操作を登録し、必要な失効通知とホストの処理をロック外に予約する。</summary>
        private void Begin(Node node, ScenePhase phase)
        {
            node.Phase = phase;
            if (phase == ScenePhase.Stopping) Unpublish(node);
            var operation = node.Work = new Operation(this, node, ++_lastOperation, phase);
            Trace(SceneEventKind.Begin, node.Id, phase, operation);
            _operations++;
            Defer(operation, static (runtime, op) => { _ = runtime.InvokeAsync(op); });
        }

        /// <summary>実行中の操作への中止通知をロックの外で行う。</summary>
        private void CancelAfterUnlock(Operation operation) => Defer(operation, static (runtime, op) =>
            runtime.SignalCancellation(op.Source, op.InstanceId, op.Phase));

        /// <summary>対象の段階に応じたローダーや実体の処理を呼び、成否を状態変更キューに戻す。</summary>
        private async Task InvokeAsync(Operation operation)
        {
            var node = operation.Target;
            Watch(operation);
            var token = operation.Source.Token;
            var marker = _hook.Value = new Hook();
            try
            {
                switch (operation.Phase)
                {
                    case ScenePhase.Loading:
                        var request = new SceneLoadRequest(node.Definition, operation.InstanceId, operation.Id);
                        operation.Loaded = await _loader.LoadAsync(request, token)
                            ?? throw new InvalidOperationException("The loader returned no instance.");
                        break;
                    case ScenePhase.Starting:
                        await node.Instance!.ActivateAsync(operation.Activation!, token);
                        ValidateExports(operation.Activation!);
                        break;
                    case ScenePhase.Stopping:
                        if (node.Lifetime != null) SignalCancellation(node.Lifetime, operation.InstanceId, operation.Phase);
                        await node.Instance!.DeactivateAsync(token);
                        break;
                    case ScenePhase.Unloading:
                        await node.Instance!.UnloadAsync(token);
                        break;
                }
            }
            catch (Exception ex)
            {
                operation.Failure = ex;
            }
            finally
            {
                marker.Running = false;
                _hook.Value = null;
            }
            Post(operation, static (runtime, op) => runtime.ProcessResult(op));
        }

        /// <summary>ロード待ちの間にキューに届いた消失や期限切れを反映してから、検証の要否を決める。</summary>
        private void ProcessResult(Operation operation)
        {
            if (operation.Loaded == null || operation.Target.Missing || operation.Timeout != null)
                Complete(operation);
            else
                Defer(operation, static (runtime, op) => runtime.ValidateLoaded(op));
        }

        /// <summary>ネイティブのロードが返した実体をロックの外で検証する。</summary>
        private void ValidateLoaded(Operation operation)
        {
            var marker = _hook.Value = new Hook();
            try { operation.Loaded!.Validate(); }
            catch (Exception error) { operation.Failure = error; }
            finally
            {
                marker.Running = false;
                _hook.Value = null;
            }
            Post(operation, static (runtime, op) => runtime.Complete(op));
        }

        /// <summary>中止を通知し、トークンの登録処理が送出した例外を診断に残す。</summary>
        private void SignalCancellation(CancellationTokenSource source, SceneInstanceId id, ScenePhase phase)
        {
            try { source.Cancel(); }
            catch (AggregateException error) { Trace(SceneEventKind.CallbackFailed, id, phase, error: error); }
        }

        /// <summary>有効期間の終了を通知してキャンセル元を破棄する。</summary>
        private void CancelLifetime(CancellationTokenSource source, SceneInstanceId id, ScenePhase phase)
        {
            SignalCancellation(source, id, phase);
            source.Dispose();
        }

        /// <summary>世代を照合し、消失、期限超過、通常完了の順に結果の扱いを決める。</summary>
        private void Complete(Operation op)
        {
            var node = op.Target;
            var loaded = op.Loaded;
            var failure = op.Failure;
            if (node.Work != op || node.Id != op.InstanceId) return;
            if (op.StagingFailure != null && (failure == null || failure is OperationCanceledException))
                failure = op.StagingFailure;

            bool late = node.Phase == ScenePhase.Quarantined;
            FinishOperation(node, op, loaded, failure, late);

            if (node.Missing)
            {
                ForgetMissing(node);
                return;
            }

            if (late)
            {
                CompleteLate(node, op, failure);
                return;
            }

            if (op.Timeout != null && (failure != null || op.Phase is ScenePhase.Loading or ScenePhase.Starting))
                failure = op.Timeout;

            if (failure != null)
            {
                if (op.Phase is ScenePhase.Stopping or ScenePhase.Unloading)
                {
                    Quarantine(node, op, failure);
                    return;
                }

                FailRequests(node, op.Phase, failure);
            }

            AdvancePhase(node, op.Phase, failure == null);
            Mark(node);
            if (node.Parents == null) return;
            foreach (var parent in node.Parents)
            {
                RecordReady(parent, node);
                Mark(parent);
            }
        }

        /// <summary>実際に処理が完了した時点で監視と実行枠を返し、起動用トークンだけは停止まで残す。</summary>
        private void FinishOperation(Node node, Operation op, ISceneInstance? loaded, Exception? failure, bool late)
        {
            Trace(SceneEventKind.End, node.Id, op.Phase, op, error: failure);
            op.Timer?.Dispose();
            node.Work = null;
            _operations--;

            if (op.Phase == ScenePhase.Loading)
            {
                _loads--;
                if (late) _stalledLoads--;
                node.Instance = loaded;
            }

            if (op.Phase == ScenePhase.Starting) node.Lifetime = op.Source;
            else op.Source.Dispose();

            if (op.Phase != ScenePhase.Stopping || failure != null) return;
            node.Lifetime?.Dispose();
            node.Lifetime = null;
            EndActivation(node);
        }

        /// <summary>通常完了後の段階を確定する。失敗した起動にも停止処理を通し、公開物を残さない。</summary>
        private void AdvancePhase(Node node, ScenePhase completed, bool succeeded)
        {
            switch (completed)
            {
                case ScenePhase.Loading:
                    node.Phase = node.Instance == null ? ScenePhase.Absent : ScenePhase.Held;
                    if (node.Instance == null) EndUnload(node);
                    break;

                case ScenePhase.Starting:
                    node.Phase = ScenePhase.Active;
                    if (!succeeded || node.Target != SceneMode.Run || _blocked.Contains(node))
                        Begin(node, ScenePhase.Stopping);
                    else
                        Publish(node);
                    break;

                case ScenePhase.Stopping:
                    node.Phase = ScenePhase.Held;
                    Propagate(node, node.StopOwner);
                    Finish(node.StopOwner);
                    node.StopOwner = null;
                    break;

                case ScenePhase.Unloading:
                    node.Phase = ScenePhase.Absent;
                    node.Instance = null;
                    EndUnload(node);
                    break;
            }
        }

        /// <summary>返却元が存在しない外部消失では、ルートが依存先の後始末を引き受ける。</summary>
        private void EndUnload(Node node)
        {
            var cause = node.UnloadOwner ?? new CleanupPath(new Cleanup(Root, null), node.Id.Key);
            node.UnloadOwner = null;
            Propagate(node, cause);
            Finish(cause);
        }
    }
}
