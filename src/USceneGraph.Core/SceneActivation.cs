namespace USceneGraph
{
    public sealed partial class SceneActivation
    {
        internal SceneActivation(SceneInstanceId instance, long id)
        {
            InstanceId = instance;
            ActivationId = id;
        }

        public SceneInstanceId InstanceId { get; }
        public long ActivationId { get; }
    }
}
