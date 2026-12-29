using System;
using UnityEngine;
using USceneGraph.Navigation;

namespace USceneGraph.Unity
{
    // Application.backgroundLoadingPriority is process-wide. Only participate when explicitly enabled.
    internal sealed class UnityLoadingPriority : IDisposable
    {
        private static int _foreground, _speculative;
        private static ThreadPriority _previous;
        private readonly bool _high;
        private bool _disposed;

        internal static IDisposable Enter(NavigationLoad kind) => new UnityLoadingPriority(kind);

        private UnityLoadingPriority(NavigationLoad kind)
        {
            UnitySceneLoader.CheckThread();
            if (_foreground + _speculative == 0) _previous = Application.backgroundLoadingPriority;
            _high = kind == NavigationLoad.Foreground;
            if (_high) _foreground++; else _speculative++;
            Apply();
        }

        private static void Apply() => Application.backgroundLoadingPriority =
            _foreground > 0 ? ThreadPriority.High : _speculative > 0 ? ThreadPriority.BelowNormal : _previous;

        public void Dispose()
        {
            if (_disposed) return;
            UnitySceneLoader.CheckThread();
            _disposed = true;
            if (_high) _foreground--; else _speculative--;
            Apply();
        }
    }
}
