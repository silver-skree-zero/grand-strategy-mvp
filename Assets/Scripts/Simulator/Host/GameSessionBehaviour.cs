using System;
using System.Collections.Generic;
using UnityEngine;
using RogueAI.Sim;
using System.Diagnostics;

/// <summary>
/// Unity host for the simulation. Creates the GameSession, adds the
/// configured players, and owns the SimDriver that runs queued commands and
/// then however many whole ticks the chosen speed owes.
///
/// Two ways to drive it:
///   externalDriver = true   your Simulator object calls Step(...) once per
///                           frame (the intended setup; see Simulator_Update_Replacement.cs.txt).
///   externalDriver = false  this script drives itself from the speed steps below.
///
/// Visuals (Earth rotation, sun) should read PresentationTimeUtc, which moves
/// smoothly between ticks but never passes the next unfinished one.
///
/// Debug hotkeys (Ctrl held): 1-4 view player 1-4; 0 toggles the viewed
/// player between a human and an idle controller; Space cycles speed.
/// </summary>
[DefaultExecutionOrder(-100)]
public class GameSessionBehaviour : MonoBehaviour
{
    public enum ControllerKind { Human, Idle, Neutral }

    [Serializable]
    public class PlayerSetup
    {
        public string name = "Player";
        public Faction faction = Faction.Red;
        public ControllerKind controller = ControllerKind.Idle;
        public bool startingViewer;
    }

    [SerializeField] private List<PlayerSetup> players = new List<PlayerSetup>
    {
        new PlayerSetup { name = "Red",   faction = Faction.Red,   controller = ControllerKind.Idle },
        new PlayerSetup { name = "Blue",  faction = Faction.Blue,  controller = ControllerKind.Idle },
        new PlayerSetup { name = "White", faction = Faction.White, controller = ControllerKind.Human, startingViewer = true },
    };

    [Header("Calendar")]
    [SerializeField] private int startYear = 2026;
    [SerializeField] private int startMonth = 1;
    [SerializeField] private int startDay = 1;
    [Tooltip("Game time per simulation tick. 24 = daily ticks.")]
    [SerializeField] private float tickLengthHours = 24f;

    [Header("Speed")]
    [Tooltip("Ticks per real second for each speed step. Step 0 should be 0 (paused).")]
    [SerializeField] private float[] ticksPerSecondSteps = { 0f, 1f, 3f, 7f };
    [SerializeField] private int speedIndex = 1;
    [Tooltip("Most real milliseconds a frame may spend running ticks before the game slows down instead.")]
    [SerializeField] private float maxTickMsPerFrame = 10f;

    [Header("Driving")]
    [Tooltip("True when another script (the legacy Simulator) calls Step() each frame.")]
    [SerializeField] private bool externalDriver = true;

    [Header("Debug")]
    [SerializeField] private bool debugHotkeys = true;
    [SerializeField] private ulong seed = 1337;
    
    public static GameSessionBehaviour Instance { get; private set; }
    public GameSession Session { get; private set; }
    public SimDriver Driver { get; private set; }

    /// <summary>Smooth game time for visuals. Never ahead of the next tick.</summary>
    public DateTime PresentationTimeUtc => Session.Clock.PresentationTimeUtc;

    public IRandom Random { get; private set; }

    public int SpeedIndex
    {
        get => speedIndex;
        set => speedIndex = Mathf.Clamp(value, 0, ticksPerSecondSteps.Length - 1);
    }

    public bool Paused => Driver == null || Driver.TicksPerSecond <= 0.0;

    public double TickLengthSeconds => Session.Clock.TickLength.TotalSeconds;

    /// <summary>
    /// Advances the simulation for one frame. gameSecondsPerRealSecond is your
    /// timeScale (0 = paused). Runs queued commands, then the whole ticks owed.
    /// Call exactly once per frame, and only when externalDriver is true.
    /// </summary>
    public int Step(float realDeltaSeconds, float gameSecondsPerRealSecond)
    {
        Driver.TicksPerSecond = gameSecondsPerRealSecond <= 0f ? 0.0 : gameSecondsPerRealSecond / TickLengthSeconds;
        Driver.MaxTickMsPerFrame = maxTickMsPerFrame;
        // Clamp so a long hitch (loading, breakpoint) doesn't owe a flood of ticks.
        return Driver.Update(Mathf.Min(realDeltaSeconds, 0.25f));
    }

    private void Awake()
    {
        Instance = this;

        Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);

        Random = new SimRandom(seed);

        UnityEngine.Debug.Log("Random number generator seeded with value: " + seed);

        Session = new GameSession(
            new DateTime(startYear, startMonth, startDay, 0, 0, 0, DateTimeKind.Utc),
            TimeSpan.FromHours(Mathf.Max(tickLengthHours, 0.01f)),
            Random);
        Driver = new SimDriver(Session) { MaxTickMsPerFrame = maxTickMsPerFrame };
        Session.Systems.SystemFailed += (name, e) => UnityEngine.Debug.LogError("Sim system '" + name + "' failed: " + e);

        Player viewer = null;
        foreach (var setup in players)
        {
            IPlayerController controller = null;
            switch(setup.controller) {
                case ControllerKind.Human:
                    controller = (IPlayerController)new HumanController();
                    break;
                case ControllerKind.Neutral:
                    controller = (IPlayerController)new NeutralController();
                    break;
                case ControllerKind.Idle:
                default:
                    controller = new IdleController();
                    break;
            }
            Player p = Session.AddPlayer(setup.name, setup.faction, controller);
            if (setup.startingViewer) {
                viewer = p;
            }
        }
        if (viewer != null) Session.SetViewer(viewer);
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    private void Update()
    {
        if (debugHotkeys) HandleHotkeys();
        if (externalDriver) return;

        Driver.TicksPerSecond = ticksPerSecondSteps.Length == 0 ? 0.0 : ticksPerSecondSteps[speedIndex];
        Driver.MaxTickMsPerFrame = maxTickMsPerFrame;
        // Clamp so a long hitch (loading, breakpoint) doesn't owe a flood of ticks.
        Driver.Update(Mathf.Min(Time.unscaledDeltaTime, 0.25f));
    }

    private void HandleHotkeys()
    {
        if (!(Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))) return;

        for (int i = 0; i < 9 && i < Session.Players.Count; i++)
            if (Input.GetKeyDown(KeyCode.Alpha1 + i)) Session.SetViewer(Session.Players[i]);

        if (Input.GetKeyDown(KeyCode.Alpha0) && Session.Viewer != null)
        {
            Player v = Session.Viewer;
            Session.SetController(v, v.Controller.IsHuman ? (IPlayerController)new IdleController() : new HumanController());
        }

        if (!externalDriver && Input.GetKeyDown(KeyCode.Space) && ticksPerSecondSteps.Length > 0)
            SpeedIndex = (speedIndex + 1) % ticksPerSecondSteps.Length;
    }

    private string SpeedLabel()
    {
        if (Paused) return "paused";
        TimeSpan perSecond = TimeSpan.FromTicks((long)(Session.Clock.TickLength.Ticks * Driver.TicksPerSecond));
        return perSecond.TotalDays >= 1.0 ? perSecond.TotalDays.ToString("0.#") + " days/s"
                                          : perSecond.TotalHours.ToString("0.#") + " h/s";
    }

    private void OnGUI()
    {
        if (!debugHotkeys || Session?.Viewer == null) return;
        Player v = Session.Viewer;
        string lag = Driver.IsLagging ? "   LAGGING" : "";
        GUI.Label(new Rect(10, Screen.height - 26, 900, 22),
            "Viewing: " + v.Name + " [" + v.Controller.Name + "]   " +
            Session.Clock.SimTimeUtc.ToString("yyyy-MM-dd HH:mm") + "   Tick " + Session.Tick +
            "   " + SpeedLabel() + lag);
    }

    public void RequestStop()
    {
        Driver.RequestStop();
    }
}
