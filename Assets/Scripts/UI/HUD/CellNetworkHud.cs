using UnityEngine.UIElements;

/// <summary>Adds a "Blue cells" button to the map modes. Like the heat map, it goes on top of the current mode.</summary>
public sealed class CellNetworkHud
{
    public CellNetworkHud(VisualElement root, CellNetworkLayer layer)
    {
        var panel = root.Q<VisualElement>("mode-panel");
        if (panel == null || layer == null) return;
        var button = new Button { name = "btn-cells", text = "Blue cells" };
        button.AddToClassList("hud-button");
        button.AddToClassList("mode-button");
        button.clicked += () => layer.SetVisible(!layer.Visible);
        layer.VisibleChanged += on => button.EnableInClassList("active", on);
        panel.Add(button);
    }
}
