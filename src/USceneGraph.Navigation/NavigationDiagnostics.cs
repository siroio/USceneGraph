using System;
using System.Collections.Generic;

namespace USceneGraph.Navigation
{
    public enum NavigationEventKind { Begin, Stage, EffectBegin, EffectEnd, Diagnostic, End, Rejected }
    public enum NavigationStage { Idle, Checking, Acquiring, Preparing, Opening, Closing, Animating, Restoring, Releasing, Quarantined }

    public sealed class ScreenInfo
    {
        public string Screen { get; }
        public string Tab { get; }
        public long EntryId { get; }
        public bool Modal { get; }
        public long? ScopeId { get; }
        public long? OwnerScopeId { get; }
        public string? Owner { get; }
        public bool HasInput { get; }
        public IReadOnlyList<SceneKey> Scenes { get; }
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

    public readonly struct NavigationEvent
    {
        public long TransitionId { get; }
        public NavigationEventKind Kind { get; }
        public NavigationAction Action { get; }
        public NavigationStage Stage { get; }
        public string Target { get; }
        public NavigationStatus? Outcome { get; }
        public TimeSpan Elapsed { get; }
        public string? Error { get; }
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

    public sealed class NavigationSnapshot
    {
        public Guid RuntimeId { get; }
        public string Tab { get; }
        public long TransitionId { get; }
        public NavigationStage Stage { get; }
        public string WaitingFor { get; }
        public TimeSpan Elapsed { get; }
        public bool Emergency { get; }
        public int Quarantined { get; }
        public IReadOnlyList<ScreenInfo> Entries { get; }
        public IReadOnlyList<NavigationEvent> History { get; }
        public IReadOnlyList<SceneKey> Preloads { get; }
        public IReadOnlyList<ScreenResourceInfo> Resources { get; }
        public long ResidentMiB { get; }
        public long BudgetMiB { get; }
        public int ResourceHits { get; }
        public int ResourceStarts { get; }
        internal NavigationSnapshot(Guid runtime, string tab, long transition, NavigationStage stage, string waiting,
            TimeSpan elapsed, bool emergency, int quarantined, ScreenInfo[] entries, NavigationEvent[] events, SceneKey[] preloads,
            ScreenResourceInfo[] resources, long resident, long budget, int hits, int starts)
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
            Resources = Array.AsReadOnly(resources);
            ResidentMiB = resident;
            BudgetMiB = budget;
            ResourceHits = hits;
            ResourceStarts = starts;
        }
    }
}
