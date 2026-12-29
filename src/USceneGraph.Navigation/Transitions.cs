using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    public enum TransitionOrder { Default, Cross, OutIn }

    [Flags]
    public enum TransitionStep { Cover = 1, Close = 2, Release = 4, Load = 8, Open = 16, Reveal = 32 }

    /// <summary>Returns a validated plan for this intent. Asynchronous work belongs in Before or After.</summary>
    public interface ITransition
    {
        TransitionRecipe Plan(NavigationIntent intent);
    }

    /// <summary>Overrides for a single navigation. Unspecified values use the normal route and host defaults.</summary>
    public sealed class TransitionRequest
    {
        public static readonly TransitionRequest Immediate = new(immediate: true);
        public ITransition? Transition { get; }
        public ITransitionEffect? Effect { get; }
        public bool IsImmediate { get; }

        public TransitionRequest(ITransition? transition = null, ITransitionEffect? effect = null, bool immediate = false)
        {
            Transition = transition;
            Effect = effect;
            IsImmediate = immediate;
        }
    }

    /// <summary>Each group runs concurrently. The host alone owns input, commit, rollback and resource release.</summary>
    public sealed class TransitionRecipe : ITransition
    {
        public static readonly TransitionRecipe Sequential = new(TransitionStep.Cover, TransitionStep.Load,
            TransitionStep.Close, TransitionStep.Open, TransitionStep.Reveal);
        public static readonly TransitionRecipe Parallel = new(TransitionStep.Cover, TransitionStep.Load,
            TransitionStep.Close | TransitionStep.Open, TransitionStep.Reveal);
        public static readonly TransitionRecipe Cross = new(TransitionStep.Cover | TransitionStep.Load,
            TransitionStep.Close | TransitionStep.Open | TransitionStep.Reveal);
        public static readonly TransitionRecipe OutIn = new(TransitionStep.Cover, TransitionStep.Close,
            TransitionStep.Release, TransitionStep.Load, TransitionStep.Open, TransitionStep.Reveal);
        public IReadOnlyList<TransitionStep> Groups { get; }
        public bool ReleaseBeforeLoad { get; }

        internal readonly struct Hook
        {
            public readonly TransitionStep Step;
            public readonly bool After;
            public readonly Func<NavigationIntent, CancellationToken, Task> Run;
            public Hook(TransitionStep step, bool after, Func<NavigationIntent, CancellationToken, Task> run)
            {
                Step = step;
                After = after;
                Run = run;
            }
        }

        internal readonly Hook[] Hooks = Array.Empty<Hook>();
        TransitionRecipe ITransition.Plan(NavigationIntent intent) => this;

        /// <summary>Run before the whole group containing step. Does not modify this recipe.</summary>
        public TransitionRecipe Before(TransitionStep step, Func<NavigationIntent, CancellationToken, Task> run) =>
            new(this, step, false, run);

        /// <summary>Run after the whole group containing step. Does not modify this recipe.</summary>
        public TransitionRecipe After(TransitionStep step, Func<NavigationIntent, CancellationToken, Task> run) =>
            new(this, step, true, run);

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

        // Presenting or replacing a dialog must keep its underlying page alive.
        // Preserve the callbacks for the steps still executed by the safe schedule.
        internal TransitionRecipe KeepPrevious() => Hooks.Length == 0 ? Sequential : new TransitionRecipe(Hooks);

        private TransitionRecipe(Hook[] hooks)
        {
            Groups = Sequential.Groups;
            Hooks = hooks;
        }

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

    /// <summary>Per-transition overlay. Finish must synchronously detach it, including on cancellation or timeout.</summary>
    public interface ITransitionEffect
    {
        void Begin(NavigationIntent intent);
        Task CoverAsync(CancellationToken token);
        Task RevealAsync(CancellationToken token);
        void Update(float deltaTime);
        void Finish();
    }
}
