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

        internal EventInstance Enqueue(EventDefinition definition, DateTime nowUtc)
        {
            if (definition.fireOnlyOnce) _fired.Add(definition.id);
            var instance = new EventInstance { Id = _nextInstanceId++, TemplateId = definition.id, FiredUtc = nowUtc };
            _pending.Add(instance);
            InstanceQueued?.Invoke(instance);
            return instance;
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
