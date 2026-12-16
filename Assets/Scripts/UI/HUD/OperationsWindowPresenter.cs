using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine.UIElements;
using RogueAI.Sim;

/// <summary>
/// Drives one instance of OperationsWindow.uxml.
///
///   Left    NATIONAL (every operation you can see) and one entry per organization you own.
///   Middle  the operations (and unanswered requests) for that scope, plus "New operation...".
///   Right   the selected operation, with Execute (when ready) and Abort.
///
/// "New operation..." opens a dialog over the window: pick a template, pick the
/// organization that carries it out, and the target is whatever is selected on the map
/// (the targetProvider you hand in). Nothing here writes to the data layer: every
/// action is a command, and failures come back as a message under the buttons.
///
/// Stockpiles and slots are not shown yet; both are unlimited.
///
/// Redraws happen on a 200 ms timer when something changed, never inside a tick.
/// </summary>
public sealed class OperationsWindowPresenter
{
    private const int HistoryShown = 20;       // finished operations kept in the list

    private readonly TemplateContainer _container;
    private readonly VisualElement _window;
    private readonly GameSession _session;
    private readonly Func<EntityId> _target;
    private readonly OperationsView _view;

    private readonly VisualElement _national, _detailRows, _fill, _createPanel, _createRows;
    private readonly ScrollView _orgsList, _opsList, _templatesList;
    private readonly Label _listTitle, _dName, _dSub, _dDesc, _message, _cName, _cSub, _cDesc, _cTarget;
    private readonly Button _newButton, _execute, _abort, _create;
    private readonly DropdownField _exec;
    private readonly Toggle _auto;
    private readonly IVisualElementScheduledItem _poll;

    // Scratch lists (reused so a refresh does not allocate).
    private readonly List<Organization> _orgs = new List<Organization>();
    private readonly List<Operation> _all = new List<Operation>();
    private readonly List<Operation> _scoped = new List<Operation>();
    private readonly List<OperationRequest> _requests = new List<OperationRequest>();
    private readonly List<OperationTemplate> _templates = new List<OperationTemplate>();
    private readonly List<int> _execChoices = new List<int>();

    private Player _viewer;
    private HumanController _human;
    private int _scopeOrg;                    // 0 = national
    private bool _selIsRequest;
    private int _selId;                       // 0 = nothing selected
    private bool _abortArmed;
    private IVisualElementScheduledItem _abortReset;
    private bool _createOpen;
    private string _templateKey;
    private EntityId _lastTarget;
    private string _pendingMessage;
    private bool _dirty = true;
    private bool _closed;

    // ---------------------------------------------------------------------------------------

    /// <summary>Opens the window, or closes it if it is already open (so a button can toggle it).</summary>
    public static OperationsWindowPresenter Toggle(VisualTreeAsset template, VisualElement layer, GameSession session, Func<EntityId> targetProvider)
    {
        if (template == null || layer == null || session == null) return null;

        var existing = layer.Q<VisualElement>("ops-window");
        if (existing != null && existing.userData is OperationsWindowPresenter open && !open._closed)
        {
            open.Close();
            return null;
        }

        TemplateContainer container = template.Instantiate();
        container.style.flexShrink = 0;
        layer.Add(container);
        return new OperationsWindowPresenter(container, session, targetProvider);
    }

    private OperationsWindowPresenter(TemplateContainer container, GameSession session, Func<EntityId> targetProvider)
    {
        _container = container;
        _session = session;
        _target = targetProvider;
        _view = new OperationsView(session);

        _window = container.Q<VisualElement>("ops-window");
        _window.userData = this;

        _national = container.Q<VisualElement>("ops-national");
        _orgsList = container.Q<ScrollView>("ops-orgs");
        _opsList = container.Q<ScrollView>("ops-list");
        _listTitle = container.Q<Label>("ops-list-title");
        _newButton = container.Q<Button>("ops-new");
        _dName = container.Q<Label>("ops-d-name");
        _dSub = container.Q<Label>("ops-d-sub");
        _dDesc = container.Q<Label>("ops-d-desc");
        _detailRows = container.Q<VisualElement>("ops-d-rows");
        _fill = container.Q<VisualElement>("ops-d-fill");
        _execute = container.Q<Button>("ops-execute");
        _abort = container.Q<Button>("ops-abort");
        _message = container.Q<Label>("ops-message");

        _createPanel = container.Q<VisualElement>("ops-create");
        _templatesList = container.Q<ScrollView>("ops-templates");
        _cName = container.Q<Label>("ops-c-name");
        _cSub = container.Q<Label>("ops-c-sub");
        _cDesc = container.Q<Label>("ops-c-desc");
        _createRows = container.Q<VisualElement>("ops-c-rows");
        _exec = container.Q<DropdownField>("ops-c-exec");
        _cTarget = container.Q<Label>("ops-c-target");
        _auto = container.Q<Toggle>("ops-c-auto");
        _create = container.Q<Button>("ops-c-create");

        container.Q<Button>("ops-close").clicked += Close;
        _newButton.clicked += OpenCreate;
        _execute.clicked += OnExecute;
        _abort.clicked += OnAbort;
        container.Q<Button>("ops-c-back").clicked += CloseCreate;
        _create.clicked += OnCreate;

        _view.Changed += MarkDirty;
        _session.ViewerChanged += OnViewerChanged;
        _session.ControllerChanged += OnControllerChanged;
        BindViewer(_session.Viewer);

        container.RegisterCallback<DetachFromPanelEvent>(_ => Release());
        _poll = _window.schedule.Execute(Poll).Every(200);
        Refresh();
    }

    public void Close() => _container.RemoveFromHierarchy();   // Release() runs on detach

    private void Release()
    {
        if (_closed) return;
        _closed = true;
        _poll.Pause();
        _view.Changed -= MarkDirty;
        _view.Dispose();
        _session.ViewerChanged -= OnViewerChanged;
        _session.ControllerChanged -= OnControllerChanged;
        UnbindHuman();
    }

    // ---- Wiring ---------------------------------------------------------------------------

    private void MarkDirty() => _dirty = true;

    private void OnViewerChanged(Player previous, Player current)
    {
        BindViewer(current);
        _scopeOrg = 0; _selId = 0; _abortArmed = false;
        CloseCreate();
        _dirty = true;
    }

    private void OnControllerChanged(Player player, IPlayerController oldController, IPlayerController newController)
    {
        if (player == _viewer) { BindViewer(_viewer); _dirty = true; }
    }

    private void BindViewer(Player viewer)
    {
        UnbindHuman();
        _viewer = viewer;
        _human = viewer != null ? viewer.Controller as HumanController : null;
        if (_human != null) _human.CommandResolved += OnCommandResolved;
    }

    private void UnbindHuman()
    {
        if (_human != null) _human.CommandResolved -= OnCommandResolved;
        _human = null;
    }

    // Can run inside the driver's command step: only remember the text.
    private void OnCommandResolved(ICommand command, CommandResult result)
    {
        bool ours = command is CreateOperationCommand || command is ExecuteOperationCommand
                    || command is CancelOperationCommand || command is CancelRequestCommand;
        if (ours && !result.Ok) _pendingMessage = result.Reason ?? "That did not work";
    }

    private void Poll()
    {
        if (_closed) return;
        if (_pendingMessage != null) { ShowMessage(_pendingMessage); _pendingMessage = null; }

        // The map selection is not a table, so the dialog watches it directly.
        bool targetMoved = false;
        if (_createOpen) { EntityId now = CurrentTarget(); if (now != _lastTarget) { _lastTarget = now; targetMoved = true; } }

        if (_dirty || targetMoved) Refresh();
    }

    private EntityId CurrentTarget() => _target != null ? _target() : default;

    private void ShowMessage(string text)
    {
        _message.text = text;
        _message.RemoveFromClassList("hidden");
        _message.schedule.Execute(() => _message.AddToClassList("hidden")).StartingIn(6000);
    }

    // ---- Drawing --------------------------------------------------------------------------

    private void Refresh()
    {
        _dirty = false;
        if (_viewer == null) { _dName.text = "No player"; return; }

        _view.GetOrganizations(_viewer, _orgs);
        if (_scopeOrg != 0 && _orgs.FindIndex(o => o.Id == _scopeOrg) < 0) _scopeOrg = 0;

        _view.GetOperations(_viewer, 0, _all);
        BuildScope();
        BuildList();
        BuildDetail();
        if (_createOpen) BuildCreate();
    }

    private void BuildScope()
    {
        _national.Clear();
        _national.Add(ScopeItem("All organizations", ActiveCount(0), 0));

        Rebuild(_orgsList, () =>
        {
            for (int i = 0; i < _orgs.Count; i++)
                _orgsList.Add(ScopeItem(_orgs[i].Name, ActiveCount(_orgs[i].Id), _orgs[i].Id));
            if (_orgs.Count == 0) _orgsList.Add(Dim("You have no organizations."));
        });
    }

    private VisualElement ScopeItem(string name, int active, int orgId)
    {
        var item = new VisualElement();
        item.AddToClassList("list-item");
        item.EnableInClassList("selected", _scopeOrg == orgId);

        var label = new Label(name);
        label.AddToClassList("item-main");
        item.Add(label);

        var count = new Label(active > 0 ? active.ToString() : "");
        count.AddToClassList("item-state");
        item.Add(count);

        item.RegisterCallback<ClickEvent>(_ => { _scopeOrg = orgId; _selId = 0; _abortArmed = false; Refresh(); });
        return item;
    }

    private int ActiveCount(int orgId)
    {
        int n = 0;
        for (int i = 0; i < _all.Count; i++)
        {
            Operation op = _all[i];
            if (orgId != 0 && op.ExecutorOrgId != orgId) continue;
            if (op.State == OperationState.Preparing || op.State == OperationState.Ready || op.State == OperationState.Executing) n++;
        }
        return n;
    }

    private void BuildList()
    {
        _listTitle.text = _scopeOrg == 0 ? "NATIONAL OPERATIONS" : OrgName(_scopeOrg).ToUpperInvariant() + " OPERATIONS";

        _view.GetOperations(_viewer, _scopeOrg, _scoped);
        _view.GetRequests(_viewer, _requests);

        // Active first (ready ones on top), then the most recent finished ones.
        var active = new List<Operation>();
        var finished = new List<Operation>();
        for (int i = 0; i < _scoped.Count; i++)
        {
            Operation op = _scoped[i];
            bool done = op.State == OperationState.Resolved || op.State == OperationState.Cancelled;
            (done ? finished : active).Add(op);
        }
        active.Sort((a, b) =>
        {
            int ra = a.State == OperationState.Ready ? 0 : 1, rb = b.State == OperationState.Ready ? 0 : 1;
            return ra != rb ? ra.CompareTo(rb) : a.Id.CompareTo(b.Id);
        });
        finished.Sort((a, b) => b.Id.CompareTo(a.Id));
        if (finished.Count > HistoryShown) finished.RemoveRange(HistoryShown, finished.Count - HistoryShown);

        Rebuild(_opsList, () =>
        {
            // Requests nobody has answered yet.
            for (int i = 0; i < _requests.Count; i++)
            {
                OperationRequest r = _requests[i];
                if (r.Status != RequestStatus.Pending) continue;
                if (_scopeOrg != 0 && r.ExecutorOrgId != _scopeOrg) continue;
                _opsList.Add(RequestItem(r));
            }
            for (int i = 0; i < active.Count; i++) _opsList.Add(OperationItem(active[i], false));
            for (int i = 0; i < finished.Count; i++) _opsList.Add(OperationItem(finished[i], true));
            if (_opsList.contentContainer.childCount == 0) _opsList.Add(Dim("Nothing planned. Use \"New operation...\"."));
        });

        _newButton.SetEnabled(_orgs.Count > 0 && _human != null);
    }

    private VisualElement OperationItem(Operation op, bool dim)
    {
        OperationProgress progress = _view.Describe(op);
        var (status, css) = Status(op, progress);

        var item = new VisualElement();
        item.AddToClassList("list-item");
        item.EnableInClassList("selected", !_selIsRequest && _selId == op.Id);
        item.EnableInClassList("dim", dim);

        var text = new VisualElement();
        text.AddToClassList("item-text");
        var name = new Label(progress.Template != null ? progress.Template.Name : op.TemplateKey);
        name.AddToClassList("item-main");
        var sub = new Label(OrgName(op.ExecutorOrgId) + "  ->  " + TargetName(op.Target));
        sub.AddToClassList("item-sub");
        text.Add(name); text.Add(sub);
        item.Add(text);

        var state = new Label(status);
        state.AddToClassList("item-state");
        if (css != null) state.AddToClassList(css);
        item.Add(state);

        int id = op.Id;
        item.RegisterCallback<ClickEvent>(_ => SelectRow(false, id));
        return item;
    }

    private VisualElement RequestItem(OperationRequest r)
    {
        _session.Data.Operations.Templates.TryGet(r.TemplateKey, out OperationTemplate template);

        var item = new VisualElement();
        item.AddToClassList("list-item");
        item.EnableInClassList("selected", _selIsRequest && _selId == r.Id);

        var text = new VisualElement();
        text.AddToClassList("item-text");
        var name = new Label(template != null ? template.Name : r.TemplateKey);
        name.AddToClassList("item-main");
        var sub = new Label(OrgName(r.ExecutorOrgId) + "  ->  " + TargetName(r.Target));
        sub.AddToClassList("item-sub");
        text.Add(name); text.Add(sub);
        item.Add(text);

        var state = new Label("Awaiting answer");
        state.AddToClassList("item-state");
        item.Add(state);

        int id = r.Id;
        item.RegisterCallback<ClickEvent>(_ => SelectRow(true, id));
        return item;
    }

    private void SelectRow(bool isRequest, int id)
    {
        _selIsRequest = isRequest; _selId = id; _abortArmed = false;
        _message.AddToClassList("hidden");
        Refresh();
    }

    private void BuildDetail()
    {
        _detailRows.Clear();
        _abort.text = "Abort";

        if (_selId == 0) { ClearDetail("Select an operation", "", ""); return; }

        if (_selIsRequest)
        {
            if (!_session.Data.Operations.Requests.TryGet(_selId, out OperationRequest r) || r.Status != RequestStatus.Pending)
            { _selId = 0; ClearDetail("Select an operation", "", ""); return; }

            _session.Data.Operations.Templates.TryGet(r.TemplateKey, out OperationTemplate t);
            _dName.text = t != null ? t.Name : r.TemplateKey;
            _dSub.text = "Request awaiting an answer";
            _dDesc.text = t != null ? t.Description : "";
            AddRow(_detailRows, "Asked of", OrgName(r.ExecutorOrgId));
            AddRow(_detailRows, "Target", TargetName(r.Target));
            SetFill(0f);
            _execute.SetEnabled(false);
            _abort.text = "Withdraw";
            _abort.SetEnabled(_human != null);
            return;
        }

        if (!_session.Data.Operations.Operations.TryGet(_selId, out Operation op) || !op.KnownBy.Contains(_viewer.Id))
        { _selId = 0; ClearDetail("Select an operation", "", ""); return; }

        OperationProgress p = _view.Describe(op);
        var (status, _) = Status(op, p);

        _dName.text = p.Template != null ? p.Template.Name : op.TemplateKey;
        _dSub.text = op.Category + "  /  " + op.Tier;
        _dDesc.text = p.Template != null ? p.Template.Description : "";

        AddRow(_detailRows, "Carried out by", OrgName(op.ExecutorOrgId));
        AddRow(_detailRows, "Ordered by", op.RequesterOrgId == 0 ? "You" : OrgName(op.RequesterOrgId));
        AddRow(_detailRows, "Target", TargetName(op.Target));
        AddRow(_detailRows, "Status", status);
        if (op.State == OperationState.Preparing)
        {
            AddRow(_detailRows, "Stages", p.StagesDone + " of " + p.StagesTotal);
            if (p.TicksToStageEnd > 0) AddRow(_detailRows, "Stage ends in", Span(p.TicksToStageEnd));
        }
        if (op.State == OperationState.Resolved) AddRow(_detailRows, "Outcome", op.Outcome.ToString());
        if (op.AutoExecute && op.State != OperationState.Resolved && op.State != OperationState.Cancelled)
            AddRow(_detailRows, "When ready", "Executes by itself");

        float fraction = p.StagesTotal > 0 ? (float)p.StagesDone / p.StagesTotal : 0f;
        if (op.State == OperationState.Ready || op.State == OperationState.Executing || op.State == OperationState.Resolved) fraction = 1f;
        SetFill(fraction);

        _execute.SetEnabled(_human != null && op.State == OperationState.Ready);
        bool abortable = op.State == OperationState.Preparing || op.State == OperationState.Ready;
        _abort.SetEnabled(_human != null && abortable);
        if (_abortArmed && abortable) _abort.text = "Confirm abort?";
    }

    private void ClearDetail(string title, string sub, string desc)
    {
        _dName.text = title; _dSub.text = sub; _dDesc.text = desc;
        SetFill(0f);
        _execute.SetEnabled(false);
        _abort.SetEnabled(false);
    }

    private void SetFill(float fraction) => _fill.style.width = Length.Percent(Math.Max(0f, Math.Min(1f, fraction)) * 100f);

    // ---- Actions --------------------------------------------------------------------------

    private void OnExecute()
    {
        if (_human == null || _selId == 0 || _selIsRequest) return;
        _human.Submit(new ExecuteOperationCommand { OperationId = _selId });
        _abortArmed = false;
    }

    private void OnAbort()
    {
        if (_human == null || _selId == 0) return;

        if (_selIsRequest)
        {
            _human.Submit(new CancelRequestCommand { RequestId = _selId });
            return;
        }

        // Aborting gives up the work done so far, so it takes two clicks.
        if (!_abortArmed)
        {
            _abortArmed = true;
            _abort.text = "Confirm abort?";
            _abortReset?.Pause();
            _abortReset = _abort.schedule.Execute(() => { _abortArmed = false; if (!_closed) BuildDetail(); }).StartingIn(3000);
            return;
        }

        _abortArmed = false;
        _abortReset?.Pause();
        _human.Submit(new CancelOperationCommand { OperationId = _selId });
    }

    // ---- New operation dialog ------------------------------------------------------------

    private void OpenCreate()
    {
        if (_human == null || _orgs.Count == 0) return;

        _view.GetTemplates(_viewer, _templates);
        _templates.Sort((a, b) => a.Tier != b.Tier ? a.Tier.CompareTo(b.Tier) : string.CompareOrdinal(a.Name, b.Name));

        _templateKey = _templates.Count > 0 ? _templates[0].Key : null;

        _execChoices.Clear();
        var names = new List<string>();
        int defaultIndex = 0;
        for (int i = 0; i < _orgs.Count; i++)
        {
            _execChoices.Add(_orgs[i].Id);
            names.Add(_orgs[i].Name);
            if (_orgs[i].Id == _scopeOrg) defaultIndex = i;
        }
        _exec.choices = names;
        _exec.index = defaultIndex;

        _auto.value = false;
        _lastTarget = CurrentTarget();
        _createOpen = true;
        _createPanel.RemoveFromClassList("hidden");
        BuildCreate();
    }

    private void CloseCreate()
    {
        _createOpen = false;
        _createPanel.AddToClassList("hidden");
    }

    private void BuildCreate()
    {
        Rebuild(_templatesList, () =>
        {
            for (int i = 0; i < _templates.Count; i++)
            {
                OperationTemplate t = _templates[i];
                var item = new VisualElement();
                item.AddToClassList("list-item");
                item.EnableInClassList("selected", t.Key == _templateKey);

                var label = new Label(t.Name);
                label.AddToClassList("item-main");
                item.Add(label);
                var tag = new Label(t.Tier + " " + t.Category);
                tag.AddToClassList("item-state");
                item.Add(tag);

                string key = t.Key;
                item.RegisterCallback<ClickEvent>(_ => { _templateKey = key; BuildCreate(); });
                _templatesList.Add(item);
            }
            if (_templates.Count == 0) _templatesList.Add(Dim("No operations are available to you."));
        });

        _createRows.Clear();
        OperationTemplate template = _templates.Find(x => x.Key == _templateKey);
        if (template == null)
        {
            _cName.text = ""; _cSub.text = ""; _cDesc.text = ""; _cTarget.text = "";
            _create.SetEnabled(false);
            _auto.SetEnabled(false);
            return;
        }

        _cName.text = template.Name;
        _cSub.text = template.Category + "  /  " + template.Tier;
        _cDesc.text = template.Description;

        TimeSpan total = TimeSpan.Zero;
        var totals = new Dictionary<string, float>();
        var order = new List<string>();
        foreach (MilestoneDef m in template.Milestones)
        {
            total += m.GetDuration();
            if (m.cost == null) continue;
            foreach (ResourceCostDef c in m.cost)
            {
                if (!totals.ContainsKey(c.id)) { totals[c.id] = 0f; order.Add(c.id); }
                totals[c.id] += c.amount;
            }
        }
        AddRow(_createRows, "Preparation", template.Milestones.Count + (template.Milestones.Count == 1 ? " stage, " : " stages, ") + Duration(total));
        var cost = new StringBuilder();
        foreach (string id in order) { if (cost.Length > 0) cost.Append(", "); cost.Append(_session.Data.Economy.Resources.NameOf(id)).Append(' ').Append(totals[id]); }
        AddRow(_createRows, "Needs", cost.Length > 0 ? cost.ToString() : "Nothing");
        AddRow(_createRows, "Needs your go-ahead", template.RequiresPlayer ? "Yes" : "No");

        // "Execute when ready" is not allowed for operations that need the player to approve.
        _auto.SetEnabled(!template.RequiresPlayer);
        if (template.RequiresPlayer) _auto.value = false;

        bool needsTarget = template.TargetKind != EntityKind.None;
        EntityId target = CurrentTarget();
        bool targetOk = !needsTarget || (target.IsValid && target.Kind == template.TargetKind);
        _cTarget.EnableInClassList("banner", !targetOk);
        _cTarget.EnableInClassList("ops-desc", targetOk);
        _cTarget.text = !needsTarget ? "No target needed"
                      : targetOk ? "Target: " + TargetName(target)
                      : "Select a " + template.TargetKind + " on the map.";

        _create.SetEnabled(targetOk && _exec.index >= 0 && _exec.index < _execChoices.Count);
    }

    private void OnCreate()
    {
        if (_human == null) return;
        OperationTemplate template = _templates.Find(x => x.Key == _templateKey);
        if (template == null || _exec.index < 0 || _exec.index >= _execChoices.Count) return;

        EntityId target = template.TargetKind == EntityKind.None ? default : CurrentTarget();
        _human.Submit(new CreateOperationCommand
        {
            TemplateKey = template.Key,
            ExecutorOrgId = _execChoices[_exec.index],
            RequesterOrgId = 0,
            Target = target,
            AutoExecute = _auto.value && !template.RequiresPlayer,
        });
        CloseCreate();
    }

    // ---- Text helpers --------------------------------------------------------------------

    private (string Text, string Css) Status(Operation op, OperationProgress p)
    {
        switch (op.State)
        {
            case OperationState.Preparing:
                if (op.Stall == StallReason.Resources) return ("Waiting for resources", "stalled");
                if (op.Stall == StallReason.Slot) return ("Waiting for a slot", "stalled");
                string left = p.TicksToStageEnd > 0 ? "  " + Span(p.TicksToStageEnd) : "";
                return ("Stage " + Math.Min(p.StagesDone + 1, Math.Max(1, p.StagesTotal)) + "/" + p.StagesTotal + left, null);
            case OperationState.Ready:     return ("READY", "ready");
            case OperationState.Executing: return ("Executing", "ready");
            case OperationState.Resolved:  return (op.Outcome == OperationOutcome.Succeeded ? "Succeeded" : "Failed",
                                                   op.Outcome == OperationOutcome.Succeeded ? null : "failed");
            default:                       return ("Aborted", null);
        }
    }

    private string Span(int ticks) => Duration(TimeSpan.FromTicks(_session.Clock.TickLength.Ticks * ticks));

    private static string Duration(TimeSpan t)
    {
        if (t.TotalDays >= 1.0) return t.TotalDays.ToString("0.#") + " d";
        if (t.TotalHours >= 1.0) return t.TotalHours.ToString("0.#") + " h";
        if (t.TotalMinutes >= 1.0) return t.TotalMinutes.ToString("0") + " min";
        return "<1 min";
    }

    private string OrgName(int id)
        => id != 0 && _session.Data.Organizations.TryGet(id, out Organization org) ? org.Name : "You";

    private string TargetName(EntityId target)
    {
        if (!target.IsValid) return "-";
        var data = _session.Data;
        switch (target.Kind)
        {
            case EntityKind.Region:       if (data.Regions.TryGet(target.Value, out Region r)) return r.Name; break;
            case EntityKind.Asset:        if (data.Assets.TryGet(target.Value, out Asset a)) return a.Name; break;
            case EntityKind.Organization: if (data.Organizations.TryGet(target.Value, out Organization o)) return o.Name; break;
        }
        return target.ToString();
    }

    private static Label Dim(string text)
    {
        var label = new Label(text);
        label.AddToClassList("item-sub");
        label.style.whiteSpace = WhiteSpace.Normal;
        return label;
    }

    private static void AddRow(VisualElement parent, string label, string value)
    {
        var row = new VisualElement();
        row.AddToClassList("row");
        var l = new Label(label); l.AddToClassList("row-label");
        var v = new Label(value); v.AddToClassList("row-value");
        row.Add(l); row.Add(v);
        parent.Add(row);
    }

    // Clears and refills a scroll list without losing where the player had scrolled to.
    private static void Rebuild(ScrollView list, Action fill)
    {
        UnityEngine.Vector2 offset = list.scrollOffset;
        list.contentContainer.Clear();
        fill();
        list.schedule.Execute(() => list.scrollOffset = offset);
    }
}
