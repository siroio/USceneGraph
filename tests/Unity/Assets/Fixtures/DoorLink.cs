using UnityEngine;
using USceneGraph.Unity;

namespace USceneGraph.Fixtures
{
    public sealed class DoorLink : MonoBehaviour
    {
        public SerializedSceneRef<GameObject> destination = new();

        [System.Serializable]
        public sealed class Branch
        {
            [SerializeReference] public Branch next;
            public SerializedSceneRef<GameObject>[] targets;
        }

        [SerializeReference] public Branch branch;
    }
}
