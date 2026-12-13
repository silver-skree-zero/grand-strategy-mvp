using System;

namespace RogueAI.Sim
{
    /// <summary>Answers a fired event. For now this just clears it from the queue; later it carries the chosen option.</summary>
    public sealed class ResolveEventCommand : ICommand
    {
        public int InstanceId;
    }

    /// <summary>
    /// The daily event check, moved from the Simulator script. It decides WHEN an
    /// event fires and queues it; showing it is the presentation layer's job.
    /// </summary>
    public static class EventSystem
    {
        /// <summary>Call once when the session is created (after Data and Commands exist).</summary>
        public static void Register(GameSession session)
        {
            session.Commands.Register<ResolveEventCommand>((s, player, cmd) =>
                s.Data.Events.Resolve(cmd.InstanceId) ? CommandResult.Success : CommandResult.Fail("No such event"));

            session.Systems.Add("events", TimeSpan.FromDays(1), Evaluate);
        }

        /// <summary>Queues the template with this id, as if it had triggered. Also the entry point for scripted "Triggered" events. Returns false for an unknown id.</summary>
        public static bool Fire(GameSession session, string templateId)
        {
            var catalog = session.Data.Events;
            if (!catalog.TryGet(templateId, out var definition)) return false;
            catalog.Enqueue(definition, session.Clock.SimTimeUtc);
            return true;
        }

        /// <summary>
        /// Raises an event window for an urgent notification, for that player only. The
        /// notification stays in the inbox either way. The window shows the title and body and is
        /// answered like any event (ResolveEventCommand). Nothing is added to the template catalog: the
        /// instance carries its own definition, so notices cost memory only while they are waiting.
        /// </summary>
        public static EventInstance FireNotice(GameSession session, Player target, GameNotification notification)
        {
            var catalog = session.Data.Events;
            var definition = new EventDefinition
            {
                id = "notice:" + notification.Id,
                title = notification.Title,
                description = notification.Body,
                scope = EventScope.Local,
                triggerType = "Triggered",
                fireOnlyOnce = false,
            };
            return catalog.Enqueue(definition, session.Clock.SimTimeUtc, target.Id, runtime: true);
        }

        private static void Evaluate(GameSession session)
        {
            var catalog = session.Data.Events;
            DateTime now = session.Clock.SimTimeUtc;
            double elapsedDays = Math.Max(1.0, session.Clock.TickLength.TotalDays);
            var definitions = catalog.Definitions;

            for (int i = 0; i < definitions.Count; i++)
            {
                var def = definitions[i];
                if (def.fireOnlyOnce && catalog.HasFired(def.id)) continue;

                switch (def.triggerType)
                {
                    case "FixedDate":
                        // As before: once the date has passed it fires every check unless fireOnlyOnce is set.
                        if (def.fixedDate != null && now.Date >= def.fixedDate.ToDateTime())
                            Fire(session, def.id);
                        break;

                    case "MeanTimeToHappen":
                        if (session.Random.MeanTimeToHappen(def.mtthDays, elapsedDays))
                            Fire(session, def.id);
                        break;

                    case "Triggered":
                        break;      // fired by other systems through Fire()
                }
            }
        }
    }
}
