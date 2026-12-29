using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    public enum TransitionOrder { Default, Cross, OutIn }

    [Flags]
    public enum TransitionStep { Cover = 1, Close = 2, Release = 4, Load = 8, Open = 16, Reveal = 32 }

    /// <summary>Each group runs concurrently. The host alone owns input, commit, rollback and resource release.</summary>
    public sealed class TransitionRecipe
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
