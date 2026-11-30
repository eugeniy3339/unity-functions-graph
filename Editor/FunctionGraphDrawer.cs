using UnityEditor;
using UnityEngine.UIElements;

namespace FunctionGraphs.EditorUI
{
    /// <summary>Shows every serialized FunctionGraph field with the graph editor (UI Toolkit).</summary>
    [CustomPropertyDrawer(typeof(FunctionGraph))]
    public class FunctionGraphDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var foldout = new Foldout { text = property.displayName, value = true };
            foldout.Add(new FunctionGraphView(property));
            return foldout;
        }
    }
}
