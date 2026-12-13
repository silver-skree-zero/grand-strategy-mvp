namespace RogueAI.Sim
{
    /// <summary>Marks messages in the sender's own inbox as read: the listed ids, or all of them.</summary>
    public sealed class MarkNotificationsReadCommand : ICommand
    {
        public int[] Ids;
        public bool All;
    }

    /// <summary>
    /// Inbox commands. Reading is player state, so the UI changes it through a command like
    /// everything else. (Answering a message that needs a response is AcknowledgeNotificationCommand.)
    /// </summary>
    public static class InboxSystem
    {
        public static void Register(GameSession session)
        {
            session.Commands.Register<MarkNotificationsReadCommand>((s, player, cmd) =>
            {
                if (player.MarkRead(cmd.Ids, cmd.All) > 0) s.RaiseInboxChanged(player);
                return CommandResult.Success;
            });
        }
    }
}
