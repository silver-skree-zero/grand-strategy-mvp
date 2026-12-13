using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>A fired event waiting to be shown to (and answered by) a player.</summary>
    public sealed class EventInstance
    {
        public int Id { get; internal set; }
        public string TemplateId { get; internal set; }
        public DateTime FiredUtc { get; internal set; }
        /// <summary>What to show. For a loaded event this is its template; for a notice made on the spot it is a private copy that is not kept in the catalog. Show this one: it works for both.</summary>
        public EventDefinition Definition { get; internal set; }
        /// <summary>The player it is for. PlayerId.None = everyone (global events).</summary>
        public PlayerId Target { get; internal set; }
        /// <summary>Made on the spot for a notification (not a loaded template); its template is dropped when it is answered.</summary>
        public bool Runtime { get; internal set; }
    }

    /// <summary>
    /// Event templates (static definitions, keyed by their string id), the record
    /// of which ones have fired, and the queue of fired events nobody has
    /// answered yet. Lives at session.Data.Events. Replaces the Unity EventService.
    /// </summary>
    public sealed class EventCatalog
    {
        private readonly List<EventDefinition> _definitions = new List<EventDefinition>();
        private readonly Dictionary<string, EventDefinition> _byId = new Dictionary<string, EventDefinition>(StringComparer.Ordinal);
        private readonly HashSet<string> _fired = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<EventInstance> _pending = new List<EventInstance>();
        private int _nextInstanceId = 1;

        public IReadOnlyList<EventDefinition> Definitions => _definitions;

        /// <summary>Fired events not yet resolved, oldest first.</summary>
        public IReadOnlyList<EventInstance> Pending => _pending;

        /// <summary>Raised when an event fires. Note this happens inside a tick: queue the work, don't open UI from the handler.</summary>
        public event Action<EventInstance> InstanceQueued;

        /// <summary>Loads the templates parsed by the host. Returns a list of problems (empty ids, duplicates); bad entries are skipped.</summary>
        public List<string> Load(EventDatabase database)
        {
            var problems = new List<string>();
            _definitions.Clear();
            _byId.Clear();

            if (database == null || database.events == null)
            {
                problems.Add("Event database is empty or failed to parse.");
                return problems;
            }

            foreach (var def in database.events)
            {
                if (def == null) { problems.Add("Null event entry."); continue; }
                if (string.IsNullOrEmpty(def.id)) { problems.Add($"Event \"{def.title}\" has no id."); continue; }
                if (_byId.ContainsKey(def.id)) { problems.Add($"Duplicate event id \"{def.id}\"."); continue; }
                _byId.Add(def.id, def);
                _definitions.Add(def);
            }
            return problems;
        }

        public bool TryGet(string id, out EventDefinition definition)
        {
            if (id != null && _byId.TryGetValue(id, out definition)) return true;
            definition = null;
            return false;
        }

        public bool HasFired(string id) => id != null && _fired.Contains(id);

        /// <summary>The most unanswered notices kept per player. Past it the oldest are dropped (the inbox still has them).</summary>
        public const int MaxPendingNoticesPerPlayer = 50;

        internal EventInstance Enqueue(EventDefinition definition, DateTime nowUtc, PlayerId target = default, bool runtime = false)
        {
            if (definition.fireOnlyOnce) _fired.Add(definition.id);
            var instance = new EventInstance { Id = _nextInstanceId++, TemplateId = definition.id, FiredUtc = nowUtc, Target = target, Runtime = runtime, Definition = definition };
            if (runtime) TrimNotices(target);
            _pending.Add(instance);
            InstanceQueued?.Invoke(instance);
            return instance;
        }

        // Keeps unanswered notices bounded: a flood of urgent messages cannot grow the queue without limit.
        private void TrimNotices(PlayerId target)
        {
            int count = 0;
            for (int i = 0; i < _pending.Count; i++)
                if (_pending[i].Runtime && _pending[i].Target == target) count++;

            for (int i = 0; i < _pending.Count && count >= MaxPendingNoticesPerPlayer;)
            {
                if (_pending[i].Runtime && _pending[i].Target == target) { _pending.RemoveAt(i); count--; }
                else i++;
            }
        }

        internal bool Resolve(int instanceId)
        {
            for (int i = 0; i < _pending.Count; i++)
            {
                if (_pending[i].Id != instanceId) continue;
                _pending.RemoveAt(i);
                return true;
            }
            return false;
        }
    }
}
