using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    /// <summary>画面の切り替え順序。経路、入るセッション、ホストの順に指定を調べる。</summary>
    public enum TransitionOrder
    {
        /// <summary>上位の指定を使う。指定がなければホストのモードで順序を決める。</summary>
        Default,

        /// <summary>覆いとロードを並行し、続いて開閉と覆いの解除を並行する。</summary>
        Cross,

        /// <summary>旧画面を閉じて解放してから新画面をロードする。</summary>
        OutIn
    }

    /// <summary>一つの遷移で実行する処理。フラグを組み合わせると同じグループとして並行実行する。</summary>
    [Flags]
    public enum TransitionStep
    {
        /// <summary>切り替え前の画面を演出で覆う。</summary>
        Cover = 1,

        /// <summary>旧画面を閉じる。</summary>
        Close = 2,

        /// <summary>新画面のロード前に旧画面の資源を返す。</summary>
        Release = 4,

        /// <summary>新画面のシーンと表示用のデータを準備する。</summary>
        Load = 8,

        /// <summary>新画面を開く。</summary>
        Open = 16,

        /// <summary>画面を覆っていた演出を解除する。</summary>
        Reveal = 32
    }

    /// <summary>遷移内容に応じて実行手順を選択する。非同期作業は手順の Before または After に登録する。</summary>
    public interface ITransition
    {
        /// <summary>遷移の手順を同期的に選ぶ。</summary>
        /// <param name="intent">遷移元、遷移先、操作の情報。</param>
        /// <returns>ホストが実行する手順。</returns>
        TransitionRecipe Plan(NavigationIntent intent);
    }

    /// <summary>一回の遷移だけに適用する指定。省略した項目には通常の経路とホストの設定を使う。</summary>
    public sealed class TransitionRequest
    {
        /// <summary>今回だけ画面の開閉演出を省略する指定。</summary>
        public static readonly TransitionRequest Immediate = new(immediate: true);

        /// <summary>今回の遷移手順を選ぶ実装。</summary>
        public ITransition? Transition { get; }

        /// <summary>今回の遷移画面を覆う演出。</summary>
        public ITransitionEffect? Effect { get; }

        /// <summary>開閉のアニメーションを省略するか。</summary>
        public bool IsImmediate { get; }

        /// <summary>今回の遷移手順と演出を必要な項目だけ指定する。</summary>
        /// <param name="transition">手順を選ぶ実装。</param>
        /// <param name="effect">画面を覆う演出。</param>
        /// <param name="immediate">開閉演出を省略するか。</param>
        public TransitionRequest(ITransition? transition = null, ITransitionEffect? effect = null, bool immediate = false)
        {
            Transition = transition;
            Effect = effect;
            IsImmediate = immediate;
        }
    }

    /// <summary>順に実行する処理グループの定義。各グループ内は並行して実行し、履歴の確定や失敗時の復元はホストが担当する。</summary>
    public sealed class TransitionRecipe : ITransition
    {
        /// <summary>覆い、ロード、閉じる、開く、覆いの解除を順番に実行する。</summary>
        public static readonly TransitionRecipe Sequential = new(TransitionStep.Cover, TransitionStep.Load,
            TransitionStep.Close, TransitionStep.Open, TransitionStep.Reveal);

        /// <summary>ロードを終えた後に旧画面を閉じる処理と新画面を開く処理を並行する。</summary>
        public static readonly TransitionRecipe Parallel = new(TransitionStep.Cover, TransitionStep.Load,
            TransitionStep.Close | TransitionStep.Open, TransitionStep.Reveal);

        /// <summary>覆いとロードを並行し、次に開閉と覆いの解除を並行する。</summary>
        public static readonly TransitionRecipe Cross = new(TransitionStep.Cover | TransitionStep.Load,
            TransitionStep.Close | TransitionStep.Open | TransitionStep.Reveal);

        /// <summary>旧画面の資源を解放してから新画面のロードを開始する。</summary>
        public static readonly TransitionRecipe OutIn = new(TransitionStep.Cover, TransitionStep.Close,
            TransitionStep.Release, TransitionStep.Load, TransitionStep.Open, TransitionStep.Reveal);

        /// <summary>実行順に並んだ処理グループ。同じ要素内のフラグは並行処理を表す。</summary>
        public IReadOnlyList<TransitionStep> Groups { get; }

        /// <summary>ロードの前に旧画面の解放段階があるか。</summary>
        public bool ReleaseBeforeLoad { get; }

        /// <summary>遷移手順の直前または直後に呼び出す追加処理。</summary>
        internal readonly struct Hook
        {
            /// <summary>実行の基準になる手順。</summary>
            public readonly TransitionStep Step;

            /// <summary>真なら対象手順の完了後、偽なら開始前に呼ぶ。</summary>
            public readonly bool After;

            /// <summary>遷移内容と今回のキャンセルトークンを受け取る処理。</summary>
            public readonly Func<NavigationIntent, CancellationToken, Task> Run;

            /// <summary>追加処理に対象手順と実行タイミングを対応付ける。</summary>
            public Hook(TransitionStep step, bool after, Func<NavigationIntent, CancellationToken, Task> run)
            {
                Step = step;
                After = after;
                Run = run;
            }
        }

        /// <summary>手順の前後に呼び出す追加処理を登録順に並べたもの。</summary>
        internal readonly Hook[] Hooks = Array.Empty<Hook>();

        /// <summary>遷移内容にかかわらず定義済みの手順をそのまま返す。</summary>
        TransitionRecipe ITransition.Plan(NavigationIntent intent) => this;

        /// <summary>指定した処理を含むグループ全体の直前に作業を追加する。</summary>
        /// <param name="step">基準とする一つの処理。</param>
        /// <param name="run">遷移の情報とキャンセル要求を受け取る作業。</param>
        /// <returns>元の手順を変更せずに作った新しい手順。</returns>
        public TransitionRecipe Before(TransitionStep step, Func<NavigationIntent, CancellationToken, Task> run) =>
            new(this, step, false, run);

        /// <summary>指定した処理を含むグループ全体の直後に作業を追加する。</summary>
        /// <param name="step">基準とする一つの処理。</param>
        /// <param name="run">遷移の情報とキャンセル要求を受け取る作業。</param>
        /// <returns>元の手順を変更せずに作った新しい手順。</returns>
        public TransitionRecipe After(TransitionStep step, Func<NavigationIntent, CancellationToken, Task> run) =>
            new(this, step, true, run);

        /// <summary>元の手順を変更せずに、指定したタイミングの処理を追加する。</summary>
        private TransitionRecipe(TransitionRecipe source, TransitionStep step, bool after,
            Func<NavigationIntent, CancellationToken, Task> run)
        {
            if (run == null) throw new ArgumentNullException(nameof(run));
            if (!Enum.IsDefined(typeof(TransitionStep), step) ||
                step == TransitionStep.Release && !source.ReleaseBeforeLoad)
                throw new ArgumentOutOfRangeException(nameof(step));
            Groups = source.Groups;
            ReleaseBeforeLoad = source.ReleaseBeforeLoad;
            Hooks = new Hook[source.Hooks.Length + 1];
            Array.Copy(source.Hooks, Hooks, source.Hooks.Length);
            Hooks[source.Hooks.Length] = new Hook(step, after, run);
        }

        /// <summary>モーダルの背後の画面を維持できる実行順へ切り替え、実行する手順の追加処理を引き継ぐ。</summary>
        internal TransitionRecipe KeepPrevious() => Hooks.Length == 0 ? Sequential : new TransitionRecipe(Hooks);

        /// <summary>旧画面を解放しない手順に適用できる追加処理を選び直す。</summary>
        private TransitionRecipe(Hook[] hooks)
        {
            Groups = Sequential.Groups;
            Hooks = hooks;
        }

        /// <summary>各段階の重複や欠落、ロードと開閉の順序を検査して手順を作る。</summary>
        /// <param name="groups">実行する順に並べた処理グループ。</param>
        /// <exception cref="ArgumentException">必須処理に重複や欠落があるか、順序が成立しない場合。</exception>
        public TransitionRecipe(params TransitionStep[] groups)
        {
            const TransitionStep required = TransitionStep.Cover | TransitionStep.Load | TransitionStep.Close |
                TransitionStep.Open | TransitionStep.Reveal;
            TransitionStep seen = 0;
            foreach (var group in groups)
            {
                bool Has(TransitionStep step) => (group & step) != 0;
                if (group == 0 || (group & seen) != 0 || (group & ~(required | TransitionStep.Release)) != 0 ||
                    Has(TransitionStep.Open) && (seen & TransitionStep.Load) == 0 ||
                    Has(TransitionStep.Reveal) && (seen & TransitionStep.Cover) == 0 ||
                    Has(TransitionStep.Release) && (group != TransitionStep.Release ||
                        seen != (TransitionStep.Cover | TransitionStep.Close)))
                    throw new ArgumentException("Invalid transition order or repeated step: " + group, nameof(groups));
                seen |= group;
            }
            if ((seen & required) != required)
                throw new ArgumentException("Cover, Load, Open, Close and Reveal must each run once.", nameof(groups));
            ReleaseBeforeLoad = (seen & TransitionStep.Release) != 0;
            Groups = Array.AsReadOnly((TransitionStep[])groups.Clone());
        }
    }

    /// <summary>遷移一回の間だけ表示する演出。中止やタイムアウトでも Finish で同期的に表示先を切り離す。</summary>
    public interface ITransitionEffect
    {
        /// <summary>遷移の内容を受け取り、演出の表示先を準備する。</summary>
        /// <param name="intent">今回の遷移情報。</param>
        void Begin(NavigationIntent intent);

        /// <summary>旧画面を覆う演出を再生する。</summary>
        /// <param name="token">演出のキャンセル要求。</param>
        /// <returns>旧画面を覆い終えた時点で完了するタスク。</returns>
        Task CoverAsync(CancellationToken token);

        /// <summary>新画面を見せる演出を再生する。</summary>
        /// <param name="token">演出のキャンセル要求。</param>
        /// <returns>新画面を表示し終えた時点で完了するタスク。</returns>
        Task RevealAsync(CancellationToken token);

        /// <summary>演出中の表示を更新する。</summary>
        /// <param name="deltaTime">前フレームからの経過秒数。</param>
        void Update(float deltaTime);

        /// <summary>表示先と演出の紐付けを解除し、後続の画面に影響しない状態にする。</summary>
        void Finish();
    }
}
