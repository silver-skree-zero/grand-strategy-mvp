namespace RogueAI.Sim
{
    /// <summary>
    /// Drives the Gray slot: does nothing at all, so neutral organizations stay dormant.
    /// (IdleController, by contrast, puts everything it owns on maximum delegation.)
    /// </summary>
    public sealed class NeutralController : ControllerBase
    {
        public override string Name => "Neutral";
        public override bool IsHuman => false;
    }
}
