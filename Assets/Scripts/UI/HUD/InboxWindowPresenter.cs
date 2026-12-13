using System;
using System.Collections.Generic;
using UnityEngine.UIElements;
using RogueAI.Sim;

/// <summary>
/// Drives one instance of InboxWindow.uxml: the viewing player's messages, newest first,
/// with an Unread / All switch and a detail section for the selected one.
///
/// Info and Notice messages live only here; Urgent ones also raised an event window when they
/// arrived. Selecting a message marks it read (a MarkNotificationsReadCommand, since reading is
/// player state). "Show" jumps to what the message is about (a state, asset or organization) and
/// "Open" opens the window for its category; both are callbacks so the HUD decides what that means.
///
/// It only READS the data layer, and redraws at most five times a second when the inbox changes.
/// </summary>
public sealed class InboxWindowPresenter
{
    private const int MaxRows = 200;

    private readonly TemplateContainer _container;
    private readonly VisualElement _window;
    private readonly GameSession _session;
    private readonly Action<EntityId> _showSubject;
    private readonly Action<string> _openCategory;

    private readonly ScrollView _list;
    private readonly Label _count, _dTitle, _dSub, _dBody;
    private readonly Button _tabUnread, _tabAll, _readAll, _show, _open, _approve, _decline;
    private readonly IVisualElementScheduledItem _poll;

    private Player _viewer;
    private HumanController _human;
    private bool _unreadOnly = true;
    private int _selectedId;                  // 0 = nothing selected
    private bool _dirty = true;
    private bool _closed;

    // ---------------------------------------------------------------------------------

    /// <summary>Opens the window, or closes it if it is already open.</summary>
    public static InboxWindowPresenter Toggle(VisualTreeAsset template, VisualElement layer, GameSession session,
                                              Action<EntityId> showSubject, Action<string> openCategory)
    {
        if (template == null || layer == null || session == null) return null;

        var existing = layer.Q<VisualElement>("inbox-window");
        if (existing != null && existing.userData is InboxWindowPresenter open && !open._closed)
        {
            open.Close();
            return null;
        }

        TemplateContainer container = template.Instantiate();
        container.style.flexShrink = 0;
        layer.Add(container);
        return new InboxWindowPresenter(container, session, showSubject, openCategory);
    }

    private InboxWindowPresenter(TemplateContainer container, GameSession session, Action<EntityId> showSubject, Action<string> openCategory)
    {
        _container = container;
        _session = session;
        _showSubject = showSubject;
        _openCategory = openCategory;

        _window = container.Q<VisualElement>("inbox-window");
        _window.userData = this;

        _list = container.Q<ScrollView>("inbox-list");
        _count = container.Q<Label>("inbox-count");
        _tabUnread = container.Q<Button>("inbox-tab-unread");
        _tabAll = container.Q<Button>("inbox-tab-all");
        _readAll = container.Q<Button>("inbox-read-all");
        _dTitle = container.Q<Label>("inbox-d-title");
        _dSub = container.Q<Label>("inbox-d-sub");
        _dBody = container.Q<Label>("inbox-d-body");
        _show = container.Q<Button>("inbox-show");
        _open = container.Q<Button>("inbox-open");
        _approve = container.Q<Button>("inbox-approve");
        _decline = container.Q<Button>("inbox-decline");

        container.Q<Button>("inbox-close").clicked += Close;
        _tabUnread.clicked += () => SelectTab(true);
        _tabAll.clicked += () => SelectTab(false);
        _readAll.clicked += () => Submit(new MarkNotificationsReadCommand { All = true });
        _show.clicked += OnShow;
        _open.clicked += OnOpen;
        _approve.clicked += () => Respond(true);
        _decline.clicked += () => Respond(false);

        _session.InboxChanged += OnInboxChanged;
        _session.ViewerChanged += OnViewerChanged;
        _session.ControllerChanged += OnControllerChanged;
        BindViewer(_session.Viewer);

        container.RegisterCallback<DetachFromPanelEvent>(_ => Release());
        _poll = _window.schedule.Execute(() => { if (_dirty) Refresh(); }).Every(200);
        Refresh();
    }

    public void Close() => _container.RemoveFromHierarchy();   // Release() runs on detach

    private void Release()
    {
        if (_closed) return;
        _closed = true;
        _poll.Pause();
        _session.InboxChanged -= OnInboxChanged;
        _session.ViewerChanged -= OnViewerChanged;
        _session.ControllerChanged -= OnControllerChanged;
    }

    // Run inside whatever changed the data (a tick, a command): note it and return.
    private void OnInboxChanged(Player player) { if (player == _viewer) _dirty = true; }

    private void OnViewerChanged(Player previous, Player current)
    {
        BindViewer(current);
        _selectedId = 0;
        _dirty = true;
    }

    private void OnControllerChanged(Player player, IPlayerController oldController, IPlayerController newController)
    {
        if (player == _viewer) { BindViewer(_viewer); _dirty = true; }
    }

    private void BindViewer(Player viewer)
    {
        _viewer = viewer;
        _human = viewer != null ? viewer.Controller as HumanController : null;
    }

    private void Submit(ICommand command) { if (_human != null) _human.Submit(command); }

    private void SelectTab(bool unreadOnly)
    {
        _unreadOnly = unreadOnly;
        _tabUnread.EnableInClassList("active", unreadOnly);
        _tabAll.EnableInClassList("active", !unreadOnly);
        Refresh();
    }

    // ---- Drawing -------------------------------------------------------------------------

    private void Refresh()
    {
        _dirty = false;
        if (_viewer == null) return;

        IReadOnlyList<GameNotification> inbox = _viewer.Inbox;
        int unread = _viewer.UnreadCount;
        _count.text = _unreadOnly ? "UNREAD  (" + unread + ")" : "ALL MESSAGES  (" + inbox.Count + ")";
        _readAll.SetEnabled(_human != null && unread > 0);

        UnityEngine.Vector2 offset = _list.scrollOffset;
        _list.contentContainer.Clear();

        int shown = 0;
        GameNotification selected = null;
        for (int i = inbox.Count - 1; i >= 0 && shown < MaxRows; i--)      // newest first
        {
            GameNotification n = inbox[i];
            if (n.Id == _selectedId) selected = n;
            // The one you are reading stays in the Unread list even after it turns read.
            if (_unreadOnly && n.Read && n.Id != _selectedId) continue;
            _list.Add(Item(n));
            shown++;
        }
        if (shown == 0)
        {
            var empty = new Label(_unreadOnly ? "Nothing unread." : "Your inbox is empty.");
            empty.AddToClassList("item-sub");
            _list.Add(empty);
        }
        _list.schedule.Execute(() => _list.scrollOffset = offset);

        BuildDetail(selected);
    }

    private VisualElement Item(GameNotification n)
    {
        var item = new VisualElement();
        item.AddToClassList("list-item");
        item.AddToClassList("msg-item");
        item.AddToClassList(n.Read ? "read" : "unread");
        item.AddToClassList(n.Severity == NotificationSeverity.Urgent ? "sev-urgent" : n.Severity == NotificationSeverity.Notice ? "sev-notice" : "sev-info");
        item.EnableInClassList("selected", n.Id == _selectedId);

        var dot = new Label("●");
        dot.AddToClassList("msg-dot");
        item.Add(dot);

        var text = new VisualElement();
        text.AddToClassList("item-text");
        var title = new Label(n.Title);
        title.AddToClassList("msg-title");
        var sub = new Label(When(n) + "  -  " + Preview(n.Body));
        sub.AddToClassList("item-sub");
        text.Add(title); text.Add(sub);
        item.Add(text);

        int id = n.Id;
        item.RegisterCallback<ClickEvent>(_ => Select(id));
        return item;
    }

    private void Select(int id)
    {
        _selectedId = id;
        // Opening a message reads it.
        foreach (GameNotification n in _viewer.Inbox)
            if (n.Id == id && !n.Read) { Submit(new MarkNotificationsReadCommand { Ids = new[] { id } }); break; }
        Refresh();
    }

    private void BuildDetail(GameNotification n)
    {
        if (n == null)
        {
            _selectedId = 0;
            _dTitle.text = "Select a message";
            _dSub.text = "";
            _dBody.text = "";
            _show.AddToClassList("hidden");
            _open.AddToClassList("hidden");
            _approve.AddToClassList("hidden");
            _decline.AddToClassList("hidden");
            return;
        }

        _dTitle.text = n.Title;
        _dSub.text = Capitalize(n.Kind) + "  -  " + n.Severity + "  -  " + When(n);
        _dBody.text = n.Body ?? "";

        bool hasSubject = n.Subject.IsValid;
        _show.EnableInClassList("hidden", !hasSubject);
        _show.text = hasSubject ? "Show " + n.Subject.Kind.ToString().ToLowerInvariant() : "Show";

        string category = CategoryLabel(n.Kind);
        _open.EnableInClassList("hidden", category == null);
        if (category != null) _open.text = category;

        // A proposal from one of your organizations waits for a yes or no.
        bool awaiting = n.Kind == "proposal" && n.RequiresResponse && !n.Resolved;
        _approve.EnableInClassList("hidden", !awaiting);
        _decline.EnableInClassList("hidden", !awaiting);
    }

    private void Respond(bool approve)
    {
        GameNotification n = Find(_selectedId);
        if (n == null || n.Kind != "proposal" || n.Resolved) return;
        Submit(new RespondToProposalCommand { NotificationId = n.Id, Approve = approve });
    }

    private void OnShow()
    {
        GameNotification n = Find(_selectedId);
        if (n != null && n.Subject.IsValid) _showSubject?.Invoke(n.Subject);
    }

    private void OnOpen()
    {
        GameNotification n = Find(_selectedId);
        if (n != null) _openCategory?.Invoke(n.Kind);
    }

    // ---- Helpers --------------------------------------------------------------------------

    private GameNotification Find(int id)
    {
        if (_viewer == null) return null;
        foreach (GameNotification n in _viewer.Inbox) if (n.Id == id) return n;
        return null;
    }

    // The label for the button that opens the window a message belongs to; null = none.
    private static string CategoryLabel(string kind) => kind == "operation" ? "Open operations" : kind == "delegation" ? "Open organizations" : null;

    // Game time of the message, worked out from its tick.
    private string When(GameNotification n)
    {
        SimClock clock = _session.Clock;
        DateTime time = clock.SimTimeUtc - TimeSpan.FromTicks(clock.TickLength.Ticks * (_session.Tick - n.Tick));
        return clock.TickLength < TimeSpan.FromDays(1) ? time.ToString("d MMM yyyy HH:mm") : time.ToString("d MMM yyyy");
    }

    private static string Preview(string body)
    {
        if (string.IsNullOrEmpty(body)) return "";
        int line = body.IndexOf('\n');
        string first = line >= 0 ? body.Substring(0, line) : body;
        return first.Length > 60 ? first.Substring(0, 57) + "..." : first;
    }

    private static string Capitalize(string s) => string.IsNullOrEmpty(s) ? "" : char.ToUpperInvariant(s[0]) + s.Substring(1);
}

/// <summary>
/// Keeps an HUD button's text and colour in step with the viewing player's unread count:
/// "Inbox" when there is nothing new, "Inbox (3)" in the warning colour when there is.
/// </summary>
public sealed class InboxBadgePresenter
{
    private readonly Button _button;
    private readonly GameSession _session;
    private bool _dirty = true;

    public InboxBadgePresenter(Button button, GameSession session)
    {
        _button = button;
        _session = session;
        _session.InboxChanged += OnInboxChanged;
        _session.ViewerChanged += OnViewerChanged;
        _button.RegisterCallback<DetachFromPanelEvent>(_ =>
        {
            _session.InboxChanged -= OnInboxChanged;
            _session.ViewerChanged -= OnViewerChanged;
        });
        _button.schedule.Execute(() => { if (_dirty) Update(); }).Every(250);
        Update();
    }

    private void OnInboxChanged(Player player) { if (player == _session.Viewer) _dirty = true; }
    private void OnViewerChanged(Player previous, Player current) => _dirty = true;

    private void Update()
    {
        _dirty = false;
        int unread = _session.Viewer != null ? _session.Viewer.UnreadCount : 0;
        _button.text = unread > 0 ? "Inbox (" + unread + ")" : "Inbox";
        _button.EnableInClassList("alert", unread > 0);
    }
}
