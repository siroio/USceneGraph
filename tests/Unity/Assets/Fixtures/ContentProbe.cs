using System;
using UnityEngine;

namespace USceneGraph.Fixtures
{
    public interface ITerrain
    {
        int Enables { get; }
    }

    public sealed class ContentProbe : MonoBehaviour, ITerrain
    {
        [NonSerialized] public int Awakes;
        [NonSerialized] public int Disables;
        public int Enables { get; private set; }

        private void Awake() => Awakes++;
        private void OnEnable() => Enables++;
        private void OnDisable() => Disables++;
    }
}
