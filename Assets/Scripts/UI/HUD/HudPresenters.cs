using System;
using System.Collections.Generic;
using UnityEngine.UIElements;
using RogueAI.Sim;

/// <summary>
/// Shows the viewing player's resources (money, compute, ...) in the top strip.
/// Follows tag switching: when the viewer changes, it rebinds. It only reads;
/// label updates happen on a short timer, never inside a tick.
/// </summary>
public sealed class ResourceBarPresenter
{
    private readonly GameSession _session;
    private readonly List<(string Id, Label Value)> _items = new List<(string, Label)>();
    private Player _bound;
    private bool _dirty = true;

    public ResourceBarPresenter(VisualElement bar, GameSession session, params (string Id, string Label)[] resources)
    {
        _session = session;

        foreach (var (id, label) in resources)
        {
            var item = new VisualElement();
            item.AddToClassList("res-item");
            var name = new Label(label);
            name.AddToClassList("res-name");
            var value = new Label("-");
            value.AddToClassList("res-value");
            item.Add(name);
            item.Add(value);
            bar.Add(item);
            _items.Add((id, value));
        }

        _session.ViewerChanged += OnViewerChanged;
        Bind(_session.Viewer);

        bar.schedule.Execute(() => { if (_dirty) Refresh(); }).Every(100);
        bar.RegisterCallback<DetachFromPanelEvent>(_ => { Unbind(); _session.ViewerChanged -= OnViewerChanged; });
    }

    private void OnViewerChanged(Player previous, Player current) => Bind(current);

    private void Bind(Player player)
    {
        Unbind();
        _bound = player;
        if (_bound != null) _bound.Resources.Changed += OnResourceChanged;
        _dirty = true;
    }

    private void Unbind()
    {
        if (_bound != null) _bound.Resources.Changed -= OnResourceChanged;
        _bound = null;
    }

    private void OnResourceChanged(string id, float oldValue, float newValue) => _dirty = true;

    private void Refresh()
    {
        _dirty = false;
        foreach (var (id, label) in _items)
            label.text = _bound == null ? "-" : Describe(id);
    }

    // A capacity (compute) reads "free / total"; everything else is just its amount.
    private string Describe(string id)
    {
        float amount = _bound.Resources.Get(id);
        if (_session.Data.Economy.Resources.TryGet(id, out Resource resource) && resource.Kind == ResourceKind.Capacity)
            return Compact(amount) + " / " + Compact(_bound.Resources.Get(resource.CapacityKey));
        return Compact(amount);
    }

    /// <summary>1,234 -> 1.23K, 5,600,000 -> 5.6M.</summary>
    public static string Compact(double value)
    {
        double a = Math.Abs(value);
        if (a >= 1e12) return (value / 1e12).ToString("0.##") + "T";
        if (a >= 1e9)  return (value / 1e9).ToString("0.##") + "B";
        if (a >= 1e6)  return (value / 1e6).ToString("0.##") + "M";
        if (a >= 1e3)  return (value / 1e3).ToString("0.##") + "K";
        return value.ToString("0.##");
    }
}

/// <summary>
/// Highlights the speed button that matches the current time scale (and Pause
/// while paused). Reads Simulator.isPaused and Simulator.TimeScale, so the
/// Simulator's own button handlers stay as they are.
/// </summary>
public sealed class TimeControlsPresenter
{
    private readonly Simulator _simulator;
    private readonly Button _pause;
    private readonly (Button Button, double Scale)[] _speeds;

    public TimeControlsPresenter(VisualElement root, Simulator simulator)
    {
        _simulator = simulator;
        _pause = root.Q<Button>("PauseButton");
        _speeds = new[]
        {
            (root.Q<Button>("NormalButton"),    1.0),
            (root.Q<Button>("FastButton"),      60.0),
            (root.Q<Button>("VeryFastButton"),  3600.0),
            (root.Q<Button>("UltraFastButton"), 86400.0),
        };

        root.schedule.Execute(Update).Every(100);
    }

    private void Update()
    {
        bool paused = _simulator.isPaused || _simulator.TimeScale <= 0.0;
        _pause?.EnableInClassList("active", paused);
        foreach (var (button, scale) in _speeds)
            button?.EnableInClassList("active", !paused && Math.Abs(_simulator.TimeScale - scale) < 0.5);
    }
}
