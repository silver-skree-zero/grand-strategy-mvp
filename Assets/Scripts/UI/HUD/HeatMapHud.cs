using UnityEngine.UIElements;

/// <summary>
/// Connects the "Heat map" button to the controller, and adds one toggle per layer under it while the
/// map is shown. The heat map sits on top of whichever mode (Nations or States) is active.
/// </summary>
public sealed class HeatMapHud
{
    public HeatMapHud(VisualElement root, HeatMapController heatMap)
    {
        var button = root.Q<Button>("btn-heat");
        if (button == null || heatMap == null) return;

        var toggles = new VisualElement();
        toggles.AddToClassList("hidden");
        for (int i = 0; i < HeatMapController.LayerCount; i++)
        {
            int layer = i;
            if(!heatMap.IsLayerEnabled(layer))
                continue;
            var toggle = new Toggle(heatMap.LabelOf(layer)) { value = heatMap.IsLayerVisible(layer) };
            toggle.RegisterValueChangedCallback(e => heatMap.SetLayerVisible(layer, e.newValue));
            toggles.Add(toggle);
        }
        button.parent.Insert(button.parent.IndexOf(button) + 1, toggles);

        button.SetEnabled(true);
        button.tooltip = "";
        button.clicked += () => heatMap.SetVisible(!heatMap.Visible);
        heatMap.VisibleChanged += on =>
        {
            button.EnableInClassList("active", on);
            toggles.EnableInClassList("hidden", !on);
        };
    }
}
