using System;
using System.Collections.Generic;

namespace USceneGraph.Navigation
{
    /// <summary>履歴の一行が表す処理の区切り。</summary>
    public enum NavigationEventKind
    {
        /// <summary>ホストが遷移の実行を開始した。</summary>
        Begin,

        /// <summary>進行中の遷移が次の段階に進んだ。</summary>
        Stage,

        /// <summary>演出の実行を開始した。</summary>
        EffectBegin,

        /// <summary>演出が終了した。</summary>
        EffectEnd,

        /// <summary>付随する処理の失敗などを記録した。</summary>
        Diagnostic,

        /// <summary>一件の遷移の結果が確定した。</summary>
        End,

        /// <summary>遷移を開始する前に要求を拒否した。</summary>
        Rejected
    }

    /// <summary>ホストが現在待機している処理の種類。</summary>
    public enum NavigationStage
    {
        /// <summary>実行中の遷移がない。</summary>
        Idle,

        /// <summary>遷移の条件を検査している。</summary>
        Checking,

        /// <summary>必須シーンを取得している。</summary>
        Acquiring,

        /// <summary>表示用データやビューを準備している。</summary>
        Preparing,

        /// <summary>遷移先を表示している。</summary>
        Opening,

        /// <summary>遷移元を閉じている。</summary>
        Closing,

        /// <summary>遷移演出を実行している。</summary>
        Animating,

        /// <summary>失敗した遷移から画面を復元している。</summary>
        Restoring,

        /// <summary>不要な資源を解放している。</summary>
        Releasing,

        /// <summary>時間内に終了しなかった処理を隔離している。</summary>
        Quarantined
    }

    /// <summary>履歴上の一つの画面と、現在有効な所有者や入力状態。</summary>
    public sealed class ScreenInfo
    {
        /// <summary>画面定義の ID。</summary>
        public string Screen { get; }

        /// <summary>履歴が所属するタブの名前。</summary>
        public string Tab { get; }

        /// <summary>同じ画面を複数回開いても区別できる履歴 ID。</summary>
        public long EntryId { get; }

        /// <summary>モーダルとして表示される画面か。</summary>
        public bool Modal { get; }

        /// <summary>実体が存在するときの画面スコープ ID。履歴だけが残っている場合は未設定。</summary>
        public long? ScopeId { get; }

        /// <summary>モーダルの寿命を制限する呼び出し元のスコープ ID。</summary>
        public long? OwnerScopeId { get; }

        /// <summary>呼び出し元のスコープを識別する表示名。</summary>
        public string? Owner { get; }

        /// <summary>現在の入力先になっているか。</summary>
        public bool HasInput { get; }

        /// <summary>この画面が必要とするシーンのキー。</summary>
        public IReadOnlyList<SceneKey> Scenes { get; }

        /// <summary>履歴上の画面と、表示中のスコープや入力権の対応を記録する。</summary>
        internal ScreenInfo(string screen, string tab, long entryId, bool modal, long? scopeId, long? ownerScopeId, string? owner,
            bool input, IReadOnlyList<SceneKey> scenes)
        {
            Screen = screen;
            Tab = tab;
            EntryId = entryId;
            Modal = modal;
            ScopeId = scopeId;
            OwnerScopeId = ownerScopeId;
            Owner = owner;
            HasInput = input;
            Scenes = scenes;
        }
    }

    /// <summary>一つの遷移に属する時系列の診断記録。</summary>
    public readonly struct NavigationEvent
    {
        /// <summary>同じ操作の開始から終了までを結ぶ ID。</summary>
        public long TransitionId { get; }

        /// <summary>この記録を作成したタイミング。</summary>
        public NavigationEventKind Kind { get; }

        /// <summary>要求された操作の種類。</summary>
        public NavigationAction Action { get; }

        /// <summary>記録時点の処理段階。</summary>
        public NavigationStage Stage { get; }

        /// <summary>対象の画面や演出などを示す名前。</summary>
        public string Target { get; }

        /// <summary>結果が判明している場合の成否。</summary>
        public NavigationStatus? Outcome { get; }

        /// <summary>操作を開始してから記録までの経過時間。</summary>
        public TimeSpan Elapsed { get; }

        /// <summary>記録されたエラーの情報。問題がなければ未設定。</summary>
        public string? Error { get; }

        /// <summary>一つの遷移に属するイベントに発生段階、経過時間、結果を付ける。</summary>
        internal NavigationEvent(NavigationEventKind kind, long id, NavigationAction action, NavigationStage stage,
            string target, NavigationStatus? outcome, TimeSpan elapsed, string? error)
        {
            Kind = kind;
            TransitionId = id;
            Action = action;
            Stage = stage;
            Target = target;
            Outcome = outcome;
            Elapsed = elapsed;
            Error = error;
        }
    }

    /// <summary>一つの画面が一つのシーンを先読みしている理由。物理的な保持は他の画面と共有できる。</summary>
    public readonly struct NavigationPreloadInfo
    {
        /// <summary>先読みの対象となった画面 ID。</summary>
        public string Screen { get; }

        /// <summary>先読み中の物理シーン。</summary>
        public SceneKey Key { get; }

        /// <summary>このシーンの Hold を所有するスコープ ID。</summary>
        public long ScopeId { get; }

        /// <summary>現在の画面から実際の経路をたどる最短の遷移数。</summary>
        public int Distance { get; }

        /// <summary>選定時の優先度。再利用のためだけに残している場合は未設定。</summary>
        public int? Priority { get; }

        /// <summary>今回の計画で候補を選んだ経路の出発画面。再利用だけの場合は未設定。</summary>
        public string? RequestedBy { get; }

        /// <summary>一度表示に利用してから保持を続けているか。</summary>
        public bool Consumed { get; }

        /// <summary>保持しているシーンと、その保持を必要とする画面や経路を対応付ける。</summary>
        internal NavigationPreloadInfo(string screen, SceneKey key, long scope, int distance, int? priority, bool consumed,
            string? requestedBy)
        {
            Screen = screen;
            Key = key;
            ScopeId = scope;
            Distance = distance;
            Priority = priority;
            RequestedBy = requestedBy;
            Consumed = consumed;
        }
    }

    /// <summary>一時点の画面履歴、実行中の遷移、待機先、メモリ予算と先読みの診断情報。</summary>
    public sealed class NavigationSnapshot
    {
        /// <summary>参照先のシーンランタイムを識別する ID。</summary>
        public Guid RuntimeId { get; }

        /// <summary>現在選択しているタブ。</summary>
        public string Tab { get; }

        /// <summary>実行中または直近の遷移 ID。</summary>
        public long TransitionId { get; }

        /// <summary>現在の処理段階。遷移していないときは Idle。</summary>
        public NavigationStage Stage { get; }

        /// <summary>ホストが完了を待っている対象。</summary>
        public string WaitingFor { get; }

        /// <summary>進行中の操作の経過時間。</summary>
        public TimeSpan Elapsed { get; }

        /// <summary>通常画面の復旧ができず、リセット待ちの状態か。</summary>
        public bool Emergency { get; }

        /// <summary>処理完了まで隔離している画面の数。</summary>
        public int Quarantined { get; }

        /// <summary>タブの履歴と表示中のモーダルを含む画面一覧。</summary>
        public IReadOnlyList<ScreenInfo> Entries { get; }

        /// <summary>記録上限までの診断イベント。</summary>
        public IReadOnlyList<NavigationEvent> History { get; }

        /// <summary>自動先読みが保持または取得中のシーンキー。</summary>
        public IReadOnlyList<SceneKey> Preloads { get; }

        /// <summary>各シーンをどの画面のために保持しているかを示す一覧。</summary>
        public IReadOnlyList<NavigationPreloadInfo> PreloadReasons { get; }

        /// <summary>現在の先読み戦略を識別する名前。</summary>
        public string PreloadStrategy { get; }

        /// <summary>遷移の可否を判定しているルーターの名前。</summary>
        public string Router { get; }

        /// <summary>画面ごとの準備データの状態と利用者数。</summary>
        public IReadOnlyList<ScreenResourceInfo> Resources { get; }

        /// <summary>常駐シーンと画面データの推定合計容量。単位は MiB。</summary>
        public long ResidentMiB { get; }

        /// <summary>シーンと画面データを合わせた容量上限。単位は MiB。</summary>
        public long BudgetMiB { get; }

        /// <summary>先に準備されたデータを初めて表示に使用した回数。</summary>
        public int ResourceHits { get; }

        /// <summary>画面データの準備を開始した回数。</summary>
        public int ResourceStarts { get; }

        /// <summary>同じ時点の履歴、遷移の待機先、先読みの内訳と予算をまとめる。</summary>
        internal NavigationSnapshot(Guid runtime, string tab, long transition, NavigationStage stage, string waiting,
            TimeSpan elapsed, bool emergency, int quarantined, ScreenInfo[] entries, NavigationEvent[] events, SceneKey[] preloads,
            ScreenResourceInfo[] resources, long resident, long budget, int hits, int starts,
            NavigationPreloadInfo[] reasons, string strategy, string router)
        {
            RuntimeId = runtime;
            Tab = tab;
            TransitionId = transition;
            Stage = stage;
            WaitingFor = waiting;
            Elapsed = elapsed;
            Emergency = emergency;
            Quarantined = quarantined;
            Entries = Array.AsReadOnly(entries);
            History = Array.AsReadOnly(events);
            Preloads = Array.AsReadOnly(preloads);
            PreloadReasons = Array.AsReadOnly(reasons);
            PreloadStrategy = strategy;
            Router = router;
            Resources = Array.AsReadOnly(resources);
            ResidentMiB = resident;
            BudgetMiB = budget;
            ResourceHits = hits;
            ResourceStarts = starts;
        }
    }
}
