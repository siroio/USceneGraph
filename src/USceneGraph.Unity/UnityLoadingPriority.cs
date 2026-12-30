using System;
using UnityEngine;
using USceneGraph.Navigation;

namespace USceneGraph.Unity
{
    /// <summary>明示的に有効にした場合だけ、プロセス共通のバックグラウンドロード優先度を調整する。</summary>
    internal sealed class UnityLoadingPriority : IDisposable
    {
        /// <summary>高い読み込み優先度を要求している処理の数。残っている間は先読みより優先する。</summary>
        private static int _foreground;

        /// <summary>先読みの低優先度を要求中の処理数。</summary>
        private static int _speculative;

        /// <summary>最初の処理開始前に退避した優先度。</summary>
        private static ThreadPriority _previous;

        /// <summary>この処理が前景ロードを要求しているか。</summary>
        private readonly bool _high;

        /// <summary>この処理の要求をすでに取り下げたか。</summary>
        private bool _disposed;

        /// <summary>ロードの期間だけ優先度の要求を追加し、解除用ハンドルを返す。</summary>
        internal static IDisposable Enter(NavigationLoad kind) => new UnityLoadingPriority(kind);

        /// <summary>最初の利用者が元の値を保存し、用途別の利用件数を増やす。</summary>
        private UnityLoadingPriority(NavigationLoad kind)
        {
            UnitySceneLoader.CheckThread();
            if (_foreground + _speculative == 0) _previous = Application.backgroundLoadingPriority;
            _high = kind == NavigationLoad.Foreground;
            if (_high) _foreground++;
            else _speculative++;
            Apply();
        }

        /// <summary>前景ロードを最優先し、残りが先読みだけなら優先度を下げ、全件終了時に以前の値に戻す。</summary>
        private static void Apply() => Application.backgroundLoadingPriority =
            _foreground > 0 ? ThreadPriority.High : _speculative > 0 ? ThreadPriority.BelowNormal : _previous;

        /// <summary>自分の要求を一度だけ解除して優先度を再計算する。</summary>
        public void Dispose()
        {
            if (_disposed) return;
            UnitySceneLoader.CheckThread();
            _disposed = true;
            if (_high) _foreground--;
            else _speculative--;
            Apply();
        }
    }
}
