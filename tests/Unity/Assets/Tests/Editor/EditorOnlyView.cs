using UnityEngine.UIElements;
using USceneGraph.Navigation;
using USceneGraph.Unity;

namespace USceneGraph.Tests
{
    public sealed class EditorOnlyView : ToolkitScreen
    {
        public EditorOnlyView(ScreenContext context, int value, VisualElement parent)
            : base(context, parent, new Label(value.ToString())) { }
    }
}
