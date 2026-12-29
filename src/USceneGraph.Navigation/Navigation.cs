using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph.Navigation
{
    public enum NavigationLoad { Foreground, Speculative }
    public enum TransitionMode { Sequential, Parallel, Immediate }
    public enum NavigationAction { Push, Replace, Reset, Back, SelectTab, Present, Resolve, Recover, Shutdown, Replan, Update }
    public enum NavigationStatus
    {
        Success, Busy, Blocked, Unhandled, Stale, InvalidRoute, NeedsConfirmation, BudgetExceeded,
        Cancelled, OwnerEnded, DependencyLost, Failed, Timeout, Emergency, Disposed
    }
    public enum ModalEnd { Answered, Dismissed, OwnerEnded, DependencyLost }

    public readonly struct NavigationStamp
    {
        public Guid RuntimeId { get; }
        public long EntryId { get; }
        public long Revision { get; }
        public long HostScopeId { get; }
        internal NavigationStamp(Guid runtime, long scope, long entry, long revision)
        {
            RuntimeId = runtime;
            HostScopeId = scope;
            EntryId = entry;
            Revision = revision;
        }
    }

    public readonly struct NavigationResult
    {
        public NavigationStatus Status { get; }
        public bool Succeeded => Status == NavigationStatus.Success;
        public long TransitionId { get; }
        public NavigationStamp Stamp { get; }
        public Exception? Error { get; }
        internal NavigationResult(NavigationStatus status, long transitionId, NavigationStamp stamp, Exception? error)
        {
            Status = status;
            TransitionId = transitionId;
            Stamp = stamp;
            Error = error;
        }
        public override string ToString() => Error == null ? Status.ToString() : $"{Status} ({Error.Message})";
    }

    public readonly struct ModalResult<TResult>
    {
        public ModalEnd End { get; }
        public TResult Value { get; }
        internal ModalResult(ModalEnd end, TResult value) { End = end; Value = value; }
    }

    internal interface IReply
    {
        long EntryId { get; set; }
        void Complete(ModalEnd end, object? value);
    }

    public sealed class ModalTicket<TResult> : IReply
    {
        private readonly TaskCompletionSource<ModalResult<TResult>> _task =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly NavigationHost _host;
        internal ModalTicket(NavigationHost host) => _host = host;
        public long EntryId { get; internal set; }
        long IReply.EntryId { get => EntryId; set => EntryId = value; }
        public Task<ModalResult<TResult>> Result => _task.Task;
        public Task<NavigationResult> ResolveAsync(TResult answer, CancellationToken token = default,
            TransitionRequest? transition = null) => _host.ResolveAsync(this, answer, token, transition);

        void IReply.Complete(ModalEnd end, object? value) =>
            _task.TrySetResult(new ModalResult<TResult>(end, end == ModalEnd.Answered ? (TResult)value! : default!));
    }

    public readonly struct Presentation<TResult>
    {
        public NavigationResult Change { get; }
        public ModalTicket<TResult>? Ticket { get; }
        internal Presentation(NavigationResult change, ModalTicket<TResult> ticket)
        {
            Change = change;
            Ticket = change.Succeeded ? ticket : null;
        }
    }

    public sealed class NavigationIntent
    {
        internal NavigationIntent(NavigationAction action, ScreenDefinition? from, ScreenDefinition to,
            object? arguments, bool confirmed, Session? enteringSession = null, Route? route = null, int backSteps = 0)
        {
            Action = action;
            From = from;
            To = to;
            Arguments = arguments;
            Confirmed = confirmed;
            EnteringSession = enteringSession;
            Route = route;
            BackSteps = backSteps;
        }
        public NavigationAction Action { get; }
        public ScreenDefinition? From { get; }
        public ScreenDefinition To { get; }
        public object? Arguments { get; }
        public bool Confirmed { get; }
        public Session? EnteringSession { get; }
        public Route? Route { get; }
        public int BackSteps { get; }
    }

    /// <summary>Sampled once per Tick, including busy frames. Consume only a new press.</summary>
    public interface IBackKeyProvider
    {
        bool WasPressed();
    }

    public sealed class NavigationOptions
    {
        public IRouter? Router { get; set; }
        public IBackKeyProvider? BackKeyProvider { get; set; }
        public TransitionMode Mode { get; set; } = TransitionMode.Sequential;
        public TransitionOrder Order { get; set; }
        public Func<NavigationIntent, ITransition?>? ResolveTransition { get; set; }
        public Func<NavigationIntent, ITransitionEffect?>? CreateEffect { get; set; }
        public Func<NavigationLoad, IDisposable>? BeginLoading { get; set; }
        public TimeSpan EffectTimeout { get; set; } = TimeSpan.FromSeconds(10);
        public long MaxResidentMiB { get; set; } = long.MaxValue;
        public IPreloadStrategy? PreloadStrategy { get; set; }
        public ScenePreloadLimits Preloads { get; set; } = ScenePreloadLimits.Disabled;
        /// <summary>Zero keeps the original Routes behavior of releasing consumed holds on departure.</summary>
        public int UnpreloadAdjacentDepth { get; set; }
        public Func<NavigationIntent, NavigationStatus>? Guard { get; set; }
        public Action<bool>? EmergencyDisplay { get; set; }
        public int HistoryCapacity { get; set; } = 96;
    }

    public interface INavigation
    {
        Task<NavigationResult> PushAsync<T>(Screen<T> screen, T arguments, CancellationToken token = default,
            NavigationStamp? confirmation = null, SessionValues? sessions = null,
            TransitionRequest? transition = null);
        Task<NavigationResult> ReplaceAsync<T>(Screen<T> screen, T arguments, CancellationToken token = default,
            NavigationStamp? confirmation = null, SessionValues? sessions = null,
            TransitionRequest? transition = null);
        Task<NavigationResult> ResetAsync<T>(Screen<T> root, T arguments, string tab = "Main",
            CancellationToken token = default, NavigationStamp? confirmation = null, SessionValues? sessions = null,
            TransitionRequest? transition = null);
        Task<NavigationResult> SelectTabAsync<T>(string tab, Screen<T> root, T arguments,
            CancellationToken token = default, NavigationStamp? confirmation = null, SessionValues? sessions = null,
            TransitionRequest? transition = null);
        Task<NavigationResult> BackAsync(CancellationToken token = default, object? returnValue = null,
            NavigationStamp? confirmation = null, TransitionRequest? transition = null);
        Task<NavigationResult> BackAsync(int steps, CancellationToken token = default, object? returnValue = null,
            NavigationStamp? confirmation = null, TransitionRequest? transition = null);
        Task<Presentation<TResult>> PresentAsync<T, TResult>(SceneScope owner, Dialog<T, TResult> dialog,
            T arguments, CancellationToken token = default, SessionValues? sessions = null,
            TransitionRequest? transition = null);
        Task<NavigationPin> PreloadAsync(ScreenDefinition screen, CancellationToken token = default);
        NavigationSnapshot Inspect();
    }
}
