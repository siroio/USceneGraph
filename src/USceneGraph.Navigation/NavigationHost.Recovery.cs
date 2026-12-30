using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    public sealed partial class NavigationHost
    {
        /// <summary>失効した表示を取り除き、入力を戻せる有効な画面を探す。</summary>
        private async Task<NavigationStatus> RecoverAsync(Change op)
        {
            var removed = new List<Slot>();
            bool lostPage;
            lock (_gate)
            {
                while (_modals.Count > 0 && Top!.Invalid != null)
                {
                    var lost = Top!;
                    _modals.RemoveAt(_modals.Count - 1);
                    removed.Add(lost);
                    FinishModal(op, lost, lost.Invalid!.Value, null);
                }
                lostPage = _current?.Invalid != null;
                if (lostPage)
                {
                    removed.Add(_current!);
                    _current = null;
                    var history = _tabs[_tab];
                    history.RemoveAt(history.Count - 1);
                    _revision++;
                }
            }
            foreach (var slot in removed) await RetireAsync(op, slot);
            if (!lostPage)
            {
                if (!_emergency) await RestoreAsync(op, Top, false);
                return NavigationStatus.Success;
            }
            await DropPreloadsAsync(op);
            var pages = _tabs[_tab];
            while (pages.Count > 0 && !op.Abort.IsCancellationRequested)
            {
                if (!Map.IsBackTarget(pages[pages.Count - 1].Screen))
                {
                    lock (_gate) pages.RemoveAt(pages.Count - 1);
                    continue;
                }
                try
                {
                    var status = await ShowAsync(op, pages[pages.Count - 1]);
                    if (status == NavigationStatus.Success) return status;
                }
                catch (Exception error)
                {
                    Log(op, NavigationStatus.Failed, error);
                    if (op.Committed) return NavigationStatus.Success;
                }
                lock (_gate) pages.RemoveAt(pages.Count - 1);
            }
            lock (_gate) _tabs.Remove(_tab);
            if (!_stopping) Emergency(op, new InvalidOperationException("No usable screen remains."));
            return NavigationStatus.Emergency;
        }

        /// <summary>モーダルに終了理由を渡し、通常画面とタブの履歴を片付ける。</summary>
        private async Task ClearStackAsync(Change op, ModalEnd reason)
        {
            var removed = new List<Slot>();
            lock (_gate)
            {
                for (int i = _modals.Count - 1; i >= 0; i--)
                {
                    var modal = _modals[i];
                    FinishModal(op, modal, reason, null);
                    removed.Add(modal);
                }
                if (_current != null) removed.Add(_current);
                _modals.Clear();
                _tabs.Clear();
                _current = null;
                _input = null;
                _revision++;
            }
            foreach (var slot in removed) await RetireAsync(op, slot);
            await DropPreloadsAsync(op);
        }

        /// <summary>停止時の表示、ピン、先読みの解放を進める。</summary>
        private async Task<NavigationStatus> ShutdownAsync(Change op)
        {
            _shutdown.Dispose();
            await ClosePinsAsync();
            await ClearStackAsync(op, ModalEnd.OwnerEnded);
            if (_emergency)
            {
                try { _emergencyDisplay?.Invoke(false); }
                catch (Exception error) { Log(op, NavigationStatus.Failed, error); }
            }
            bool clear;
            lock (_gate)
            {
                _closed = true;
                clear = _quarantined.Count == 0 && _draining.Count == 0;
            }
            var release = FinishShutdownAsync(op);
            if (clear) await release;
            return NavigationStatus.Success;
        }

        /// <summary>残った解放処理を待ち、停止後の回収完了を通知する。</summary>
        private async Task FinishShutdownAsync(Change op)
        {
            await AwaitReclamationAsync();
            await ReleaseScopeAsync(op, _scope);
            _runtime.Detach(this);
            _detached.TrySetResult(true);
        }
    }
}
