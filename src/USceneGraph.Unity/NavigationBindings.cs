using System;
using System.Collections.Generic;
using System.Linq;
using USceneGraph.Navigation;
using Spec = USceneGraph.Unity.NavigationCatalogAsset.ScreenSpec;
using Section = USceneGraph.Unity.NavigationCatalogAsset.SessionSpec;

namespace USceneGraph.Unity
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class NavigationParameterAttribute : Attribute
    {
        public string Screen { get; }
        public NavigationParameterAttribute(string screen) => Screen = screen;
    }

    public sealed class NavigationBindings
    {
        private readonly Dictionary<string, Func<Spec, Session?, SceneKey[], ScreenDefinition>> _make = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Func<object?, object>> _keys = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Func<Section, SceneKey[], Session?, Session>> _sessions = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Func<ITransitionEffect>> _effects = new(StringComparer.Ordinal);

        public bool HasScreen(string id) => _make.ContainsKey(id);
        public bool HasSession(string id) => _sessions.ContainsKey(id);

        public NavigationBindings ShareBy(string id, Func<object?, object> identity)
        {
            _keys.Add(id, identity ?? throw new ArgumentNullException(nameof(identity)));
            return this;
        }

        public NavigationBindings Session(string id, Func<NavigationNode>? lifecycle)
        {
            _sessions.Add(id, (spec, keys, parent) =>
            {
                if (!string.IsNullOrEmpty(spec.arguments)) throw new ArgumentException("Expected typed session " + id);
                return new Session(id, keys, parent, Identity(id), spec.order, lifecycle);
            });
            return this;
        }

        public NavigationBindings Session<T>(string id, Func<NavigationNode>? lifecycle = null, Func<T, object>? identity = null)
        {
            _sessions.Add(id, (spec, keys, parent) =>
            {
                if (spec.arguments != typeof(T).FullName) throw new ArgumentException("Unexpected session parameter " + id);
                if (_keys.ContainsKey(id)) throw new ArgumentException("Set identity on the typed session " + id);
                return new Session<T>(id, keys, parent, identity, spec.order, lifecycle);
            });
            return this;
        }

        private Func<object?, object>? Identity(string id) => _keys.TryGetValue(id, out var get) ? get : null;

        internal Session CreateSession(Section spec, SceneKey[] keys, Session? parent, bool validating)
        {
            if (_sessions.TryGetValue(spec.id, out var make)) return make(spec, keys, parent);
            if (!validating && !string.IsNullOrWhiteSpace(spec.arguments))
                throw new ArgumentException("Bind typed session " + spec.id);
            return new Session(spec.id, keys, parent, Identity(spec.id), spec.order);
        }

        public NavigationBindings Effect(string id, Func<ITransitionEffect> factory)
        {
            _effects.Add(id, factory ?? throw new ArgumentNullException(nameof(factory)));
            return this;
        }

        internal Func<NavigationIntent, ITransitionEffect?> Effects(NavigationCatalogAsset asset)
        {
            Func<ITransitionEffect>? Find(string id)
            {
                if (string.IsNullOrWhiteSpace(id)) return null;
                return _effects.TryGetValue(id, out var make) ? make : throw new ArgumentException("Bind effect " + id);
            }
            var edges = asset.routes.ToDictionary(r => (r.from, r.to), r => Find(r.effect));
            var pages = asset.screens.ToDictionary(s => s.id, s => Find(s.effect), StringComparer.Ordinal);
            var sessions = asset.sessions.ToDictionary(s => s.id, s => Find(s.effect), StringComparer.Ordinal);
            return intent =>
            {
                Func<ITransitionEffect>? effect = null;
                if (intent.Route.HasValue && intent.From != null) edges.TryGetValue((intent.From.Id, intent.To.Id), out effect);
                if (effect == null && intent.EnteringSession != null) sessions.TryGetValue(intent.EnteringSession.Id, out effect);
                return (effect ?? pages[intent.To.Id])?.Invoke();
            };
        }

        public NavigationBindings Screen<T>(string id, Func<ScreenContext, T, NavigationView> factory,
            Func<NavigationNode>? lifecycle = null, Func<ScreenResource>? prepare = null, Func<T>? defaultArguments = null)
        {
            _make.Add(id, (spec, session, keys) =>
            {
                Check(spec, typeof(T), null, false);
                return new Screen<T>(id, factory, keys, spec.root, session, spec.singleInstance,
                    defaultArguments, lifecycle, Preparation(spec, prepare));
            });
            return this;
        }

        public NavigationBindings Screen<T, TResult>(string id, Func<ScreenContext, T, NavigationView> factory,
            Func<NavigationNode>? lifecycle = null, Func<ScreenResource>? prepare = null, Func<T>? defaultArguments = null)
        {
            _make.Add(id, (spec, session, keys) =>
            {
                Check(spec, typeof(T), typeof(TResult), false);
                return new Screen<T, TResult>(id, factory, keys, spec.root, session, spec.singleInstance,
                    defaultArguments, lifecycle, Preparation(spec, prepare));
            });
            return this;
        }

        public NavigationBindings Dialog<T, TResult>(string id, Func<ScreenContext, T, NavigationView> factory,
            Func<NavigationNode>? lifecycle = null, Func<ScreenResource>? prepare = null)
        {
            _make.Add(id, (spec, session, keys) =>
            {
                Check(spec, typeof(T), typeof(TResult), true);
                return new Dialog<T, TResult>(id, factory, keys, spec.dismissOnBack, session, spec.singleInstance,
                    lifecycle, Preparation(spec, prepare));
            });
            return this;
        }

        private static ScreenPreparation? Preparation(Spec spec, Func<ScreenResource>? prepare)
        {
            if (spec.preparationMiB == 0 && prepare == null) return null;
            if (spec.preparationMiB < 1 || prepare == null)
                throw new ArgumentException("Specify both data size and preparation factory for " + spec.id);
            return new ScreenPreparation(spec.preparationMiB, prepare);
        }

        private static void Check(Spec spec, Type arguments, Type? result, bool modal)
        {
            bool matches = spec.generateArguments
                ? Attribute.GetCustomAttribute(arguments, typeof(NavigationParameterAttribute)) is NavigationParameterAttribute attribute &&
                  attribute.Screen == spec.id
                : spec.arguments == arguments.FullName;
            var reply = spec.Modal ? spec.result : spec.backResult;
            if (!matches || spec.Modal != modal || (string.IsNullOrEmpty(reply) ? null : reply) != result?.FullName)
                throw new ArgumentException("View binding does not match the declared types of " + spec.id);
        }

        internal ScreenDefinition Create(Spec spec, Session? session, SceneKey[] keys) =>
            _make.TryGetValue(spec.id, out var factory) ? factory(spec, session, keys) :
                throw new ArgumentException("Missing view factory for " + spec.id);
    }

    public sealed class NavigationProgram
    {
        private readonly Dictionary<string, ScreenDefinition> _pages;
        private readonly Dictionary<string, Session> _sessions;
        internal NavigationProgram(Dictionary<string, ScreenDefinition> pages, Dictionary<string, Session> sessions,
            NavigationMap map, NavigationOptions options)
        {
            _pages = pages;
            _sessions = sessions;
            Map = map;
            Options = options;
        }
        public NavigationMap Map { get; }
        public NavigationOptions Options { get; }
        public Session Session(string id) => _sessions[id];
        public Session<T> Session<T>(string id) => (Session<T>)_sessions[id];
        public Screen<T> Screen<T>(string id) => (Screen<T>)_pages[id];
        public Screen<T, TResult> Screen<T, TResult>(string id) => (Screen<T, TResult>)_pages[id];
        public Dialog<T, TResult> Dialog<T, TResult>(string id) => (Dialog<T, TResult>)_pages[id];
    }
}
