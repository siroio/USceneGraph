using UnityEngine.UIElements;
using USceneGraph.Navigation;
using USceneGraph.Unity;

namespace USceneGraph.Fixtures
{
    public sealed class SharedTaskView : ToolkitScreen
    {
        public SharedTaskView(ScreenContext context, int task, VisualElement parent)
            : base(context, parent, new Label("Task " + task)) { }
    }
}
