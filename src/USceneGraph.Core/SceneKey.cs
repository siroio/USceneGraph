using System;
using System.Linq;
using System.Collections.Generic;

namespace USceneGraph
{
    public readonly struct SceneKey : IEquatable<SceneKey>, IComparable<SceneKey>
    {
        public string Value { get; }
        public SceneKey(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("A scene needs an ID.", nameof(value));
            Value = value;
        }

        public static implicit operator SceneKey(string value) => new SceneKey(value);
        public static bool operator ==(SceneKey a, SceneKey b) => a.Equals(b);
        public static bool operator !=(SceneKey a, SceneKey b) => !a.Equals(b);
        public bool Equals(SceneKey other) => Value == other.Value;
        public override bool Equals(object? obj) => obj is SceneKey key && Equals(key);
        public override int GetHashCode() => Value?.GetHashCode() ?? 0;
        public int CompareTo(SceneKey other) => StringComparer.Ordinal.Compare(Value, other.Value);
        public override string ToString() => Value ?? "<invalid>";
    }

    public sealed class SceneDefinition
    {
        public SceneKey Key { get; }
        public string AssetId { get; }
        /// <summary>Optional provider key. AssetId remains the canonical identity and diagnostics path.</summary>
        public string? LocationKey { get; }
        public IReadOnlyList<SceneKey> Requires { get; }
        public IReadOnlyList<SceneKey> PreloadTargets { get; } = Array.Empty<SceneKey>();
        public int EstimatedMiB { get; }
        public int PreloadPriority { get; }

        /// <summary>Zero cost means unknown. Targets are optional forward links, independent of Requires.</summary>
        public SceneDefinition WithPreload(int estimatedMiB, int priority = 0, params SceneKey[] targets) =>
            new SceneDefinition(this, estimatedMiB, priority, targets);

        private SceneDefinition(SceneDefinition item, int estimatedMiB, int priority, SceneKey[] targets)
        {
            if (estimatedMiB < 0) throw new ArgumentOutOfRangeException(nameof(estimatedMiB));
            if (targets == null) throw new ArgumentNullException(nameof(targets));
            if (Array.IndexOf(targets, default(SceneKey)) >= 0)
                throw new ArgumentException("Invalid preload target.", nameof(targets));
            Key = item.Key;
            AssetId = item.AssetId;
            LocationKey = item.LocationKey;
            Requires = item.Requires;
            EstimatedMiB = estimatedMiB;
            PreloadPriority = priority;
            var copy = (SceneKey[])targets.Clone();
            Array.Sort(copy);
            PreloadTargets = Array.AsReadOnly(copy);
        }

        public SceneDefinition(SceneKey key, params SceneKey[] requires) : this(key, key.Value, requires) { }

        public static SceneDefinition ForAsset(SceneKey key, string assetId, params SceneKey[] requires) =>
            new SceneDefinition(key, assetId, requires);

        public static SceneDefinition ForLocation(SceneKey key, string assetId, string locationKey, params SceneKey[] requires)
        {
            if (string.IsNullOrWhiteSpace(locationKey)) throw new ArgumentException("Invalid location.", nameof(locationKey));
            return new SceneDefinition(key, assetId, requires, locationKey);
        }

        internal SceneDefinition WithRequires(SceneKey[] requires) =>
            new SceneDefinition(Key, AssetId, requires, LocationKey)
                .WithPreload(EstimatedMiB, PreloadPriority, PreloadTargets.ToArray());

        private SceneDefinition(SceneKey key, string assetId, SceneKey[] requires, string? locationKey = null)
        {
            if (key == default) throw new ArgumentException("Invalid scene key.", nameof(key));
            if (string.IsNullOrWhiteSpace(assetId)) throw new ArgumentException("Invalid asset ID.", nameof(assetId));
            if (requires == null) throw new ArgumentNullException(nameof(requires));
            if (Array.IndexOf(requires, default(SceneKey)) >= 0)
                throw new ArgumentException("Invalid dependency key.", nameof(requires));
            Key = key;
            AssetId = assetId;
            LocationKey = locationKey;
            var copy = (SceneKey[])requires.Clone();
            Array.Sort(copy);
            Requires = Array.AsReadOnly(copy);
        }
    }
}
