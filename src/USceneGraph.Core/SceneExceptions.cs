using System;
using System.Collections.Generic;
using System.Linq;

namespace USceneGraph
{
    /// <summary>物理シーンの処理で起きた障害を、発生した段階と依存経路を添えて伝える。</summary>
    public sealed class SceneOperationException : InvalidOperationException
    {
        /// <summary>失敗した世代と段階、要求元からの経路、元の例外をまとめる。</summary>
        internal SceneOperationException(SceneInstanceId id, ScenePhase phase, IEnumerable<SceneKey> path, Exception cause)
            : base($"{phase} failed for {id}: {string.Join(" -> ", path)}", cause)
        {
            InstanceId = id;
            Phase = phase;
            Path = Array.AsReadOnly(path.ToArray());
        }

        /// <summary>障害が発生した物理シーンの ID。</summary>
        public SceneInstanceId InstanceId { get; }

        /// <summary>障害が発生した操作の段階。</summary>
        public ScenePhase Phase { get; }

        /// <summary>要求元から障害の発生源に至るシーンの経路。</summary>
        public IReadOnlyList<SceneKey> Path { get; }
    }

    /// <summary>所有権を返却する過程で発生した停止・解放の失敗をまとめた例外。</summary>
    public sealed class SceneCleanupException : AggregateException
    {
        /// <summary>所有範囲を解放する間に発生した複数の失敗をまとめる。</summary>
        internal SceneCleanupException(List<SceneOperationException> failures)
            : base("One or more scenes could not be retired.", failures)
        {
            Failures = Array.AsReadOnly(failures.ToArray());
        }

        /// <summary>回収できなかったシーンごとの失敗とその依存経路。</summary>
        public IReadOnlyList<SceneOperationException> Failures { get; }
    }

    /// <summary>安全に回収できていない世代があり、新たな取得を受け付けられないことを表す。</summary>
    public sealed class SceneUnavailableException : InvalidOperationException
    {
        /// <summary>要求されたキーと再取得を妨げている実体を記録する。</summary>
        internal SceneUnavailableException(SceneKey key, SceneInstanceId blocker)
            : base($"Cannot acquire {key} until {blocker} has been recovered.")
        {
            Blocker = blocker;
        }

        /// <summary>取得を妨げている物理シーンの ID。先にこの世代の復旧が必要。</summary>
        public SceneInstanceId Blocker { get; }
    }
}
