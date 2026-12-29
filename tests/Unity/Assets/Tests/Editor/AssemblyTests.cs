using System.Linq;
using NUnit.Framework;
using UnityEditor.Compilation;
using UnityEditor.PackageManager;
using UnityEngine;
using USceneGraph.Unity;

namespace USceneGraph.Tests
{
    public sealed class AssemblyTests
    {
        [Test]
        public void CoreAndAdapterShipTogetherWithoutTheEditorProcessorInThePlayer()
        {
            var package = PackageInfo.FindForAssembly(typeof(UnitySceneHost).Assembly);
            Assert.That(package.name, Is.EqualTo("com.siroio.uscenegraph"));
            Assert.That(PackageInfo.FindForAssembly(typeof(SceneRuntime).Assembly).resolvedPath,
                Is.EqualTo(package.resolvedPath));
            var names = CompilationPipeline.GetAssemblies(AssembliesType.Player).Select(a => a.name).ToArray();
            Assert.That(names, Does.Contain("USceneGraph.Core"));
            Assert.That(names, Does.Contain("USceneGraph.Unity"));
            Assert.That(names, Does.Contain("USceneGraph.Navigation"));
            Assert.That(names, Does.Contain("USceneGraph.Streaming"));
            foreach (var assembly in new[] { typeof(Navigation.NavigationHost).Assembly, typeof(Streaming.WorldStream).Assembly })
            {
                Assert.That(PackageInfo.FindForAssembly(assembly).resolvedPath, Is.EqualTo(package.resolvedPath));
                Assert.That(assembly.GetReferencedAssemblies().Any(name => name.Name.StartsWith("Unity")), Is.False);
            }
            Assert.That(names, Does.Not.Contain("USceneGraph.Unity.Editor"));
            Debug.Log($"USG-TEST UPM {package.name}@{package.version} source={package.source}");
        }

        [Test]
        public void CoreIsASeparateAssemblyWithoutUnityReferences()
        {
            var core = typeof(SceneRuntime).Assembly;
            Assert.That(core.GetName().Name, Is.EqualTo("USceneGraph.Core"));
            Assert.That(core.GetReferencedAssemblies().Any(a => a.Name.StartsWith("Unity")), Is.False);
        }
    }
}
