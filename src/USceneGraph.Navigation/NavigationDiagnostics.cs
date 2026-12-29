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

    /// <summary>One attribution per screen and scene. A null priority means retained for a possible return.</summary>
    public readonly struct NavigationPreloadInfo
    {
        public string Screen { get; }
        public SceneKey Key { get; }
        public long ScopeId { get; }
        public int Distance { get; }
        public int? Priority { get; }
        /// <summary>Source of the selecting edge in this plan. Null when kept only for reuse.</summary>
        public string? RequestedBy { get; }
        public bool Consumed { get; }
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
        public IReadOnlyList<NavigationPreloadInfo> PreloadReasons { get; }
        public string PreloadStrategy { get; }
        public string Router { get; }
        public IReadOnlyList<ScreenResourceInfo> Resources { get; }
        public long ResidentMiB { get; }
        public long BudgetMiB { get; }
        public int ResourceHits { get; }
        public int ResourceStarts { get; }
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
