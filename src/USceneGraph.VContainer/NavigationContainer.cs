using System;
using System.Threading;
using global::VContainer;

namespace USceneGraph.Navigation
{
    /// <summary>Creates a child scope under the nearest ancestor resolver. The caller still owns the root.</summary>
    public sealed class NavigationContainer : NavigationNode
    {
        private readonly IObjectResolver _root;
        private readonly Action<IContainerBuilder, NodeContext>? _install;
        private IScopedObjectResolver? _scope;
        public IObjectResolver Resolver => _scope ?? throw new InvalidOperationException("No active container scope.");

        public NavigationContainer(IObjectResolver root, Action<IContainerBuilder, NodeContext>? install = null)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            _install = install;
        }

        public override void Standby(NodeContext context, CancellationToken token)
        {
            if (_scope != null) throw new InvalidOperationException("Return a new NavigationContainer per node.");
            token.ThrowIfCancellationRequested();
            var parent = Nearest(context.Parent)?.Resolver ?? _root;
            _scope = parent.CreateScope(builder =>
            {
                builder.RegisterInstance(context);
                _install?.Invoke(builder, context);
            });
        }

        private static NavigationContainer? Nearest(NodeContext? context)
        {
            for (var current = context; current != null; current = current.Parent)
                if (current.Node is NavigationContainer scope) return scope;
            return null;
        }

        public static IObjectResolver For(ScreenContext context) =>
            Nearest(context.Node)?.Resolver ?? throw new InvalidOperationException("No navigation scope for this view.");

        public override void Release()
        {
            var scope = _scope;
            _scope = null;
            scope?.Dispose();
        }
    }
}
