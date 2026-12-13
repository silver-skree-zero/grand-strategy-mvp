namespace RogueAI.Sim
{
    /// <summary>
    /// Something the game tells a player: a proposal awaiting approval, a
    /// detection alert, a result. Kept on the Player (not the controller) so
    /// the inbox survives controller swaps.
    /// </summary>
    /// <summary>
    /// How loudly a notification speaks. Info and Notice go to the inbox only. Urgent also
    /// raises an event window for the player, so it cannot be missed (the inbox still keeps it).
    /// </summary>
    public enum NotificationSeverity { Info, Notice, Urgent }

    public sealed class GameNotification
    {
        public int Id { get; internal set; }
        public int Tick { get; internal set; }
        public string Kind { get; internal set; }       // e.g. "proposal", "alert", "result"
        public string Title { get; internal set; }
        public string Body { get; internal set; }
        public EntityId Subject { get; internal set; }  // what it is about, if anything
        public bool RequiresResponse { get; internal set; }
        public bool Resolved { get; internal set; }
        public NotificationSeverity Severity { get; internal set; }
        public int Reference { get; internal set; }       // id of whatever backs it (a delegation proposal), 0 = none
        public bool Read { get; internal set; }         // seen in the inbox; separate from Resolved (answered)
    }
}
