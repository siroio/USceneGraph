using System.Linq;
using NUnit.Framework;

namespace USceneGraph.Tests
{
    public sealed class AssemblyTests
    {
        [Test]
        public void CoreIsASeparateAssemblyWithoutUnityReferences()
        {
            var core = typeof(SceneRuntime).Assembly;
            Assert.That(core.GetName().Name, Is.EqualTo("USceneGraph.Core"));
            Assert.That(core.GetReferencedAssemblies().Any(a => a.Name.StartsWith("Unity")), Is.False);
        }
    }
}
