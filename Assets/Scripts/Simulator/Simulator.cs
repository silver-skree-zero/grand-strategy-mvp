using System;
using UnityEngine;
using UnityEngine.UIElements;
using RogueAI.Sim;


public class Simulator : MonoBehaviour
{
    [SerializeField] private UIDocument uiDocument;
    [SerializeField] private EventWindowController eventWindowController;
    [SerializeField] private int year = 2026;
    [SerializeField] private int month = 6;
    [SerializeField] private int day = 21;

    [SerializeField] private int hour = 12;
    [SerializeField] private int minute = 0;
    [SerializeField] private int second = 0;

    [SerializeField] private float timeScale = 1.0f;

    [SerializeField] private EventService eventService;

    [SerializeField] KeyCode toggleKey = KeyCode.F3;
    [SerializeField] float updateInterval = 0.5f;

    [SerializeField] private GameSessionBehaviour host;     // new: the simulation host

    bool _visible = true;
    float _accum;
    int _frames;
    float _timeLeft;
    string _text = "";

    public GameSession Session => host.Session;

    void OnGUI()
    {
        if (_visible) GUI.Label(new Rect(1200, 10, 220, 24), _text);
    }

    private DateTime lastEvaluationDate;

    private DateTime currentUtc;

    public int Year => year;
    public int Month => month;
    public int Day => day;
    public int Hour => hour;
    public int Minute => minute;
    public int Second => second;

    public double TimeScale => timeScale;

    public DateTime Utc => currentUtc;

    private Label dateTimeLabel;

    private double mtth = 30.0;

    private int lastMTTHDay = 0;

    public bool isPaused { get; private set; }

    void Awake() { if (host == null) host = GameSessionBehaviour.Instance; }

    private void OnEnable()
    {
        dateTimeLabel =
            uiDocument.rootVisualElement.Q<Label>("DateTimeLabel");

        Button pauseButton = uiDocument.rootVisualElement.Q<Button>("PauseButton");
        Button normalSpeedButton = uiDocument.rootVisualElement.Q<Button>("NormalButton");
        Button fastSpeedButton = uiDocument.rootVisualElement.Q<Button>("FastButton");
        Button veryFastSpeedButton = uiDocument.rootVisualElement.Q<Button>("VeryFastButton");
        Button ultraFastSpeedButton = uiDocument.rootVisualElement.Q<Button>("UltraFastButton");

        pauseButton.clicked += OnPauseClicked;
        normalSpeedButton.clicked += OnNormalSpeedClicked;
        fastSpeedButton.clicked += OnFastSpeedClicked;
        veryFastSpeedButton.clicked += OnVeryFastSpeedClicked;
        ultraFastSpeedButton.clicked += OnUltraFastSpeedClicked;

        UpdateDateTimeLabel();
    }

    private void Start()
    {
        currentUtc = new DateTime(
            year,
            month,
            day,
            hour,
            minute,
            second,
            DateTimeKind.Utc
        );

        lastEvaluationDate = Utc.Date;
        _timeLeft = updateInterval;
        host.Session.Systems.Add("legacy daily events", TimeSpan.FromDays(1), RunDailyEvents);
    }

    private void RunDailyEvents(GameSession session)
    {
        // Code in EvaluateDailyEvents may read Utc. During a tick the world is at
        // the tick's time, so point Utc at it for the duration. Update() restores
        // the smooth presentation time at the end of the frame.
        currentUtc = session.Clock.SimTimeUtc;
 
        // Evaluate all event MTTH values.
        double p = 1.0 - Math.Pow(0.5, 1.0 / mtth);
        if (UnityEngine.Random.value < p)
        {
            /*eventWindowController.Show(
                "REPEATING EVENT",
                "This event should have an MTTH of " + mtth,
                null
            );*/
        }
 
        EvaluateDailyEvents();
    }

    public void Pause()
    {
        isPaused = true;
        host.RequestStop();
    }

    public void Resume()
    {
        isPaused = false;
    }

    /*private void Update()
    {
        if (isPaused)
            return;

        currentUtc = currentUtc.AddSeconds(Time.deltaTime * timeScale);

        if(currentUtc.Day != lastMTTHDay)
        {
            //Evalue all event MTTH values;
            double p = 1.0 - Math.Pow(0.5,(1.0/mtth));
            if (UnityEngine.Random.value < p)
            {
                /*eventWindowController.Show(
                    "REPEATING EVENT",
                    "This event should have an MTTH of " + mtth,
                    null
                );*/
            /*
            }

            lastMTTHDay = currentUtc.Day;
        }

        year = currentUtc.Year;
        month = currentUtc.Month;
        day = currentUtc.Day;
        hour = currentUtc.Hour;
        minute = currentUtc.Minute;
        second = currentUtc.Second;

        dateTimeLabel.text = currentUtc.ToString("yyyy-MM-dd HH:mm:ss") + " UTC";

        //Process daily events

        DateTime currentDate = Utc.Date;

        if (currentDate != lastEvaluationDate) {

            lastEvaluationDate = currentDate;

            EvaluateDailyEvents();
        }

        if (Input.GetKeyDown(toggleKey)) _visible = !_visible;

        _timeLeft -= Time.unscaledDeltaTime;
        _accum += Time.unscaledDeltaTime;
        _frames++;

        if (_timeLeft <= 0f)
        {
            float avg = _accum / _frames;
            _text = $"{1f / avg:0} FPS ({avg * 1000f:0.0} ms)";
            _timeLeft = updateInterval;
            _accum = 0f;
            _frames = 0;
        }
    }*/

    private void Update()
    {
        // --- Debug FPS counter. Runs while paused too. ---
        if (Input.GetKeyDown(toggleKey)) _visible = !_visible;
 
        _timeLeft -= Time.unscaledDeltaTime;
        _accum += Time.unscaledDeltaTime;
        _frames++;
 
        if (_timeLeft <= 0f)
        {
            float avg = _accum / _frames;
            _text = $"{1f / avg:0} FPS ({avg * 1000f:0.0} ms)";
            _timeLeft = updateInterval;
            _accum = 0f;
            _frames = 0;
        }
 
        // --- Advance the simulation ---
        // Runs queued commands, then however many whole ticks this frame owes at
        // timeScale (game seconds per real second). 0 while paused. Daily events
        // fire from inside this call.
        host.Step(Time.unscaledDeltaTime, isPaused ? 0f : timeScale);
 
        // --- Sync the presented world ---
        // Smooth game time: moves between ticks, never passes the next unfinished
        // tick. Everything in the presentation layer keeps reading Utc.
        currentUtc = host.PresentationTimeUtc;
 
        year = currentUtc.Year;
        month = currentUtc.Month;
        day = currentUtc.Day;
        hour = currentUtc.Hour;
        minute = currentUtc.Minute;
        second = currentUtc.Second;
 
        dateTimeLabel.text = currentUtc.ToString("yyyy-MM-dd HH:mm:ss") + " UTC";
    }

    private void EvaluateDailyEvents()
    {
        foreach (EventDefinition eventDefinition in eventService.Events)
        {
            EvaluateEvent(eventDefinition);
        }
    }

    private void EvaluateEvent(EventDefinition eventDefinition)
    {
        if (eventDefinition.fireOnlyOnce &&
            eventService.HasFired(eventDefinition.id))
        {
            return;
        }

        switch (eventDefinition.triggerType)
        {
            case "FixedDate":
                EvaluateFixedDateEvent(eventDefinition);
                break;

            case "MeanTimeToHappen":
                EvaluateMtthEvent(eventDefinition);
                break;

            case "Triggered":
                // Nothing to do during daily evaluation.
                break;
        }
    }

    private void EvaluateFixedDateEvent(EventDefinition eventDefinition)
    {
        DateTime eventDate = eventDefinition.fixedDate.ToDateTime();

        if (Utc.Date < eventDate)
            return;

        FireEvent(eventDefinition);
    }

    private float CalculateDailyProbability(float mtthDays)
    {
        return 1f - Mathf.Pow(0.5f, 1f / mtthDays);
    }

    private void EvaluateMtthEvent(EventDefinition eventDefinition)
    {
        float probability =
            CalculateDailyProbability(eventDefinition.mtthDays);

        if (UnityEngine.Random.value < probability)
        {
            FireEvent(eventDefinition);
        }
    }

    private void FireEvent(EventDefinition eventDefinition)
    {
        Debug.Log(
            $"Event fired: {eventDefinition.id} " +
            $"at {Utc:yyyy-MM-dd}"
        );

        if (eventDefinition.fireOnlyOnce)
        {
            eventService.MarkFired(eventDefinition.id);
        }

        // Hand it to the UI/event presentation system.
        eventWindowController.Show(eventDefinition);
        Pause();
    }

    public void SetTimeScale(float scale)
    {
        timeScale = scale;
    }

    private void UpdateDateTimeLabel()
    {
        if (dateTimeLabel == null)
            return;

        dateTimeLabel.text =
            Utc.ToString("yyyy-MM-dd HH:mm:ss") + " UTC";
    }

    private void OnPauseClicked()
    {
        timeScale = 0.0f;
        Pause();
    }

    private void OnNormalSpeedClicked()
    {
        timeScale = 1.0f;
        Resume();
    }

    private void OnFastSpeedClicked()
    {
        timeScale = 60.0f;
        Resume();
    }

    private void OnVeryFastSpeedClicked()
    {
        timeScale = 3600.0f;
        Resume();
    }

     private void OnUltraFastSpeedClicked()
    {
        timeScale = 86400.0f;
        Resume();
    }
}