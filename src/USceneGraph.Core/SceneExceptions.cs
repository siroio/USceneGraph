using System;
using System.Collections.Generic;
using System.Linq;

namespace USceneGraph
{
    public sealed class SceneOperationException : InvalidOperationException
    {
        internal SceneOperationException(SceneInstanceId id, ScenePhase phase, IEnumerable<SceneKey> path, Exception cause)
            : base($"{phase} failed for {id}: {string.Join(" -> ", path)}", cause)
        {
            InstanceId = id;
            Phase = phase;
            Path = Array.AsReadOnly(path.ToArray());
        }

        public SceneInstanceId InstanceId { get; }
        public ScenePhase Phase { get; }
        public IReadOnlyList<SceneKey> Path { get; }
    }

    public sealed class SceneCleanupException : AggregateException
    {
        internal SceneCleanupException(List<SceneOperationException> failures)
            : base("One or more scenes could not be retired.", failures) =>
            Failures = Array.AsReadOnly(failures.ToArray());

        public IReadOnlyList<SceneOperationException> Failures { get; }
    }

    public sealed class SceneUnavailableException : InvalidOperationException
    {
        internal SceneUnavailableException(SceneKey key, SceneInstanceId blocker)
            : base($"Cannot acquire {key} until {blocker} has been recovered.") => Blocker = blocker;

        public SceneInstanceId Blocker { get; }
    }
}
