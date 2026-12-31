using System;
using System.Threading.Tasks;

namespace USceneGraph.Multiplayer
{
    /// <summary>予測中のシーン変更を記録し、ゲームが確定した tick までの要求だけを順に反映する。</summary>
    /// <remarks>
    /// 一つのタイムラインが直接保持するシーンは一つ。並行する用途はタイムラインを分ける。
    /// 入力の再計算、ゲーム状態の復元、確定 tick の決定は呼び出し側が担当する。
    /// </remarks>
    public sealed class SceneTimeline : IAsyncDisposable
    {
        /// <summary>一つの tick が最終的に要求する状態。None は利用権の返却を表す。</summary>
        private readonly struct Change
        {
            /// <summary>シミュレーションの通し番号。</summary>
            internal readonly long Tick;

            /// <summary>ゲーム側がローカルのカタログから選んだキー。</summary>
            internal readonly SceneKey Key;

            /// <summary>確定後に所有者が要求するモード。</summary>
            internal readonly SceneMode Mode;

            /// <summary>再シミュレーション時に置き換えられる値を作る。</summary>
            internal Change(long tick, SceneKey key, SceneMode mode) => (Tick, Key, Mode) = (tick, key, mode);
        }

        /// <summary>確認通知と非同期ロードの完了が同時に到着した場合の順序を保つ。</summary>
        private readonly object _gate = new();

        /// <summary>切断時に待機中の取得と保持中のシーンを一緒に返す所有者。</summary>
        private readonly SceneScope _scope;

        /// <summary>未確定および確定済みで反映待ちの変更を格納する固定長の循環バッファ。</summary>
        private readonly Change[] _changes;

        /// <summary>次に反映する要素の位置。</summary>
        private int _head;

        /// <summary>反映中の要求を含むバッファ内の変更数。</summary>
        private int _count;

        /// <summary>ロード完了にかかわらず、ゲームがすでに確定した最後の tick。</summary>
        private long _confirmed = -1;

        /// <summary>最後に反映が成功した利用権。</summary>
        private SceneLease? _current;

        /// <summary>処理中に増えた確定分も同じ処理で反映するための完了通知。</summary>
        private TaskCompletionSource<bool>? _applying;

        /// <summary>終了開始後に届く確定通知とロード結果を拒否する。</summary>
        private bool _disposed;

        /// <summary>指定した親の下で、シーン一つ分の切り替えを追跡する。</summary>
        /// <param name="parent">対戦やプレイヤーの所有範囲。</param>
        /// <param name="capacity">反映を待てる変更数。変更のない tick は容量を消費しない。</param>
        /// <param name="name">保持経路に表示する用途。</param>
        public SceneTimeline(SceneScope parent, int capacity = 64, string name = "Timeline")
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            _changes = new Change[capacity];
            _scope = (parent ?? throw new ArgumentNullException(nameof(parent))).CreateChild(name);
            _scope.Lifetime.Register(static state => ((SceneTimeline)state!).Stop(), this);
        }

        /// <summary>確定済みの最後の tick。未確定なら -1。反映の完了は ConfirmThroughAsync を待って確認する。</summary>
        public long ConfirmedThrough { get { lock (_gate) return _confirmed; } }

        /// <summary>反映中のものを含め、まだ成功していない変更の数。</summary>
        public int PendingCount { get { lock (_gate) return _count; } }

        /// <summary>現在保持しているシーンの実体 ID。返却済みや外部消失時は null。</summary>
        public SceneInstanceId? Current
        {
            get { lock (_gate) return _current?.IsValid == true ? _current.InstanceId : null; }
        }

        /// <summary>タイムライン自身の保持モード。他の所有者の要求は含めない。</summary>
        public SceneMode Mode
        {
            get { lock (_gate) return _current?.IsValid == true ? _current.Mode : SceneMode.None; }
        }

        /// <summary>シーンを読み込まず、指定した tick で必要になるシーンを記録する。同じ tick は後の指定を使う。</summary>
        /// <param name="tick">確定済みの範囲より新しく、直前の記録以降の通し番号。</param>
        /// <param name="key">カタログに定義済みのシーン。</param>
        /// <param name="mode">Run で起動、Hold で先読み。</param>
        /// <exception cref="InvalidOperationException">未反映の変更が容量に達している場合。</exception>
        public void Set(long tick, SceneKey key, SceneMode mode = SceneMode.Run)
        {
            if (mode != SceneMode.Run && mode != SceneMode.Hold) throw new ArgumentOutOfRangeException(nameof(mode));
            if (!_scope.Runtime.Catalog.Contains(key)) throw new ArgumentException("Unknown scene " + key, nameof(key));
            Record(new Change(tick, key, mode));
        }

        /// <summary>指定した tick の確定後に、このタイムラインの利用権だけを返すよう記録する。</summary>
        /// <param name="tick">変更を記録する未確定の通し番号。</param>
        public void Release(long tick) => Record(new Change(tick, default, SceneMode.None));

        /// <summary>未確定の末尾を更新する。早すぎる再入力や容量超過で過去の記録を上書きしない。</summary>
        private void Record(Change change)
        {
            lock (_gate)
            {
                CheckPrediction(change.Tick);
                if (_count > 0)
                {
                    int last = Index(_count - 1);
                    if (change.Tick < _changes[last].Tick)
                        throw new ArgumentOutOfRangeException(nameof(change.Tick), "Call RollbackFrom before resimulating.");
                    if (change.Tick == _changes[last].Tick)
                    {
                        _changes[last] = change;
                        return;
                    }
                }
                if (_count == _changes.Length) throw new InvalidOperationException("Scene timeline is full.");
                _changes[Index(_count)] = change;
                _count++;
            }
        }

        /// <summary>再計算する最初の tick 以降の予測を破棄する。確定済みの要求は取り消せない。</summary>
        /// <param name="tick">破棄を始める未確定の tick。この番号も含む。</param>
        /// <returns>破棄した変更の数。</returns>
        public int RollbackFrom(long tick)
        {
            lock (_gate)
            {
                CheckPrediction(tick);
                int before = _count;
                while (_count > 0 && _changes[Index(_count - 1)].Tick >= tick)
                {
                    _count--;
                    _changes[Index(_count)] = default;
                }
                return before - _count;
            }
        }

        /// <summary>確定範囲を広げ、対応する変更を一度ずつ順に反映する。古い通知で範囲は戻らない。</summary>
        /// <param name="tick">ゲーム側で確定した最後の tick。0 以上の通し番号。</param>
        /// <returns>反映完了を待つタスク。実行中に確定通知が重なると、後続の変更もまとめて待つ。</returns>
        /// <remarks>取得失敗時は直前のシーンを維持する。同じ確定番号で呼び直すと失敗した変更から再開する。</remarks>
        public ValueTask ConfirmThroughAsync(long tick)
        {
            _scope.Runtime.EnsureOutsideHook();
            if (tick < 0) throw new ArgumentOutOfRangeException(nameof(tick));
            TaskCompletionSource<bool> next;
            lock (_gate)
            {
                if (_disposed || !_scope.IsOpen) throw new ObjectDisposedException(nameof(SceneTimeline));
                if (tick < _confirmed && _applying == null) return default;
                if (tick > _confirmed) _confirmed = tick;
                if (_applying != null) return new ValueTask(_applying.Task);
                if (!HasChange()) return default;
                next = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _applying = next;
            }

            _ = ApplyAsync(next);
            return new ValueTask(next.Task);
        }

        /// <summary>取得を待つ間は元の所有権を残す。返却が失敗しても新しい取得は重複させない。</summary>
        private async Task ApplyAsync(TaskCompletionSource<bool> completion)
        {
            try
            {
                while (true)
                {
                    Change change;
                    SceneLease? previous;
                    lock (_gate)
                    {
                        if (_disposed || !_scope.IsOpen) throw new OperationCanceledException();
                        if (!HasChange())
                        {
                            _applying = null;
                            completion.SetResult(true);
                            return;
                        }
                        previous = _current;
                        change = _changes[_head];
                    }

                    SceneLease? next = change.Mode == SceneMode.None ? null :
                        await _scope.Runtime.AcquireAsync(_scope, change.Key, change.Mode, "Confirmed tick " + change.Tick,
                            default).ConfigureAwait(false);
                    lock (_gate)
                    {
                        if (_disposed || !_scope.IsOpen) throw new OperationCanceledException();
                        if (next != null && !next.IsValid)
                            throw new InvalidOperationException("The acquired scene was lost before confirmation.");
                        _current = next;
                        Pop();
                    }
                    if (previous != null) await previous.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                lock (_gate)
                {
                    _applying = null;
                    if (error is OperationCanceledException) completion.SetCanceled();
                    else completion.SetException(error);
                }
            }
        }

        /// <summary>すでに要求を満たしている記録を読み飛ばし、確定済みで操作が必要な記録を探す。</summary>
        private bool HasChange()
        {
            while (_count > 0 && _changes[_head].Tick <= _confirmed)
            {
                var change = _changes[_head];
                if (_current?.IsValid == true
                    ? _current.InstanceId.Key != change.Key || _current.Mode != change.Mode
                    : change.Mode != SceneMode.None) return true;
                Pop();
            }
            return false;
        }

        /// <summary>反映済みの先頭を取り除く。</summary>
        private void Pop()
        {
            _changes[_head] = default;
            _head = Index(1);
            _count--;
        }

        /// <summary>先頭からの相対位置を配列の添字に変換する。</summary>
        private int Index(int offset) => (_head + offset) % _changes.Length;

        /// <summary>予測が書き換えられる範囲を検査する。</summary>
        private void CheckPrediction(long tick)
        {
            if (_disposed || !_scope.IsOpen) throw new ObjectDisposedException(nameof(SceneTimeline));
            if (tick <= _confirmed) throw new ArgumentOutOfRangeException(nameof(tick), "Tick already confirmed.");
        }

        /// <summary>未反映の変更を破棄し、進行中の取得を取り消して全保持を返す。</summary>
        /// <returns>このタイムラインの後処理を待つタスク。</returns>
        public ValueTask DisposeAsync()
        {
            _scope.Runtime.EnsureOutsideHook();
            var applying = Stop();
            var closing = _scope.DisposeAsync();
            return applying == null ? closing : FinishAsync(closing, applying);
        }

        /// <summary>親の切断も明示的な終了と同様に扱い、残った予測を破棄する。</summary>
        private Task? Stop()
        {
            lock (_gate)
            {
                if (!_disposed)
                {
                    _disposed = true;
                    _count = 0;
                    _current = null;
                    Array.Clear(_changes, 0, _changes.Length);
                }
                return _applying?.Task;
            }
        }

        /// <summary>途中の確定処理と返却が両方済むまで待つ。終了に伴う取り消しは確定要求の呼び出し元に伝わる。</summary>
        private static async ValueTask FinishAsync(ValueTask closing, Task applying)
        {
            try { await applying.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            finally { await closing.ConfigureAwait(false); }
        }
    }
}
