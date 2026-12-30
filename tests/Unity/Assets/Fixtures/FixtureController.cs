using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using USceneGraph.Unity;

namespace USceneGraph.Fixtures
{
    public sealed class FixtureController : SceneController
    {
        public readonly List<string> Steps = new();
        public SceneHandle<ITerrain> Terrain { get; private set; }
        internal SceneActivation Activation { get; private set; }
        public bool ReadTerrainAtStop { get; private set; }
        public CancellationToken Lifetime { get; private set; }
        public string FailOnceAt { get; set; }
        public Task WaitAtStart { get; set; } = Task.CompletedTask;
        public GameObject Extra { get; set; }

        private GameObject Content => GetComponent<SceneEntry>().ContentRoot;

        public override void RegisterExports(SceneExports exports)
        {
            if (gameObject.scene.path == Paths.Terrain)
                exports.Publish<ITerrain>("Service", Content.GetComponent<ContentProbe>(), required: true);
            if (gameObject.scene.path == Paths.Audio)
                exports.Publish("Mixer", Content.GetComponent<AudioSource>(), required: true);
            if (Extra) exports.Publish("Extra", Extra);
        }

        public override Task InitializeAsync(SceneActivation activation, CancellationToken lifetime)
        {
            Activation = activation;
            Lifetime = lifetime;
            if (gameObject.scene.path == Paths.East || gameObject.scene.path == Paths.West)
                Terrain = activation.Require<ITerrain>("Terrain", "Service");
            Step("initialize", false);
            return Task.CompletedTask;
        }

        public override Task ActivateAsync(SceneActivation activation, CancellationToken lifetime)
        {
            Step("activate", true);
            return WaitAtStart;
        }

        public override Task DeactivateAsync(SceneActivation activation, CancellationToken cleanup)
        {
            ReadTerrainAtStop = Terrain.TryGet(out _);
            if (!Lifetime.IsCancellationRequested) throw new InvalidOperationException("Uncancelled activation");
            Step("deactivate", true);
            return Task.CompletedTask;
        }

        public override Task TerminateAsync(SceneActivation activation, CancellationToken cleanup)
        {
            Activation = null;
            Step("terminate", false);
            return Task.CompletedTask;
        }

        private void Step(string name, bool active)
        {
            Steps.Add(name);
            if (Content.activeInHierarchy != active) throw new InvalidOperationException("Wrong content state: " + name);
            if (FailOnceAt != name) return;
            FailOnceAt = null;
            throw new InvalidOperationException("Injected: " + name);
        }
    }
}
