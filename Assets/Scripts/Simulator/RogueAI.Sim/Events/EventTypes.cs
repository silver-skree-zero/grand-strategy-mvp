using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    // Plain data, moved from the presentation layer unchanged except for the
    // namespace. Public fields stay public so JsonUtility can still fill them
    // from the host. EventDate (with ToDateTime()) must move into this assembly too.

    public enum EventScope
    {
        Global,
        Local
    }

    [Serializable]
    public class EventDefinition
    {
        public string id;
        public string title;
        public string description;

        public EventScope scope;
        public string triggerType;      // "FixedDate", "MeanTimeToHappen" or "Triggered"

        public bool fireOnlyOnce;

        public int mtthDays;

        public EventDate fixedDate;

        public string image;
    }

    [Serializable]
    public class EventDatabase
    {
        public List<EventDefinition> events;
    }
}
