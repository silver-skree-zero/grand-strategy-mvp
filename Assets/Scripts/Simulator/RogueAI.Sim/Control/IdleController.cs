using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>
    /// The default for players nobody is driving. It does one thing: every organization it owns is set to
    /// maximum delegation (Auto, up to Strategic tier, full risk tolerance), so the organizations run themselves.
    ///
    /// It works from a one-time sweep on its first tick plus a short queue of organizations that change hands
    /// afterwards (the ownership event only queues; nothing is scanned per tick). The settings go out as
    /// SetDelegationCommands, so the usual ownership check applies and nothing is written outside the command bus.
    ///
    /// Operations that need the player (RequiresPlayer templates) cannot run on Auto; they are proposed as usual,
    /// and an idle player never answers, so they lapse after the proposal lifetime.
    /// </summary>
    public sealed class IdleController : ControllerBase
    {
        public override string Name => "Idle";
        public override bool IsHuman => false;

        private GameSession _session;
        private bool _swept;
        private readonly List<int> _pending = new List<int>();

        public override void Think(ControllerContext context)
        {
            if (_session == null)
            {
                _session = context.Session;
                _session.Ownership.Changed += OnOwnershipChanged;
            }

            if (!_swept)
            {
                _swept = true;
                var orgs = context.Session.Data.Organizations;
                for (int i = 0; i < orgs.Count; i++)
                {
                    int id = orgs.At(i).Id;
                    if (context.Session.Ownership.GetOwner(EntityId.Organization(id)) == context.Player.Id) Queue(id);
                }
                context.Session.Data.Operations.Log?.Invoke("[Idle] " + context.Player.Name + ": first tick, owns " + _pending.Count + " of " + orgs.Count + " organizations");
            }

            if (_pending.Count == 0) return;
            context.Session.Data.Operations.Log?.Invoke("[Idle] " + context.Player.Name + ": setting " + _pending.Count + " organization(s) to maximum delegation");
            for (int i = 0; i < _pending.Count; i++)
            {
                SubmitCommand(new SetDelegationCommand
                {
                    OrgId = _pending[i],
                    Level = DelegationLevel.Auto,
                    MaxAutoTier = OperationTier.Strategic,
                    RiskTolerance = 1f,
                });
            }
            _pending.Clear();
        }

        // A failed command is otherwise invisible.
        public override void OnCommandResult(ICommand command, CommandResult result)
        {
            if (command is SetDelegationCommand && !result.Ok && _session != null)
                _session.Data.Operations.Log?.Invoke("[Idle] " + (Player != null ? Player.Name : "?") + ": delegation command failed: " + result.Reason);
        }

        protected override void OnDetached()
        {
            if (_session != null) _session.Ownership.Changed -= OnOwnershipChanged;
            _session = null;
            _swept = false;
            _pending.Clear();
        }

        // Only queues. The command goes out on the next Think.
        private void OnOwnershipChanged(EntityId entity, PlayerId oldOwner, PlayerId newOwner, PlayerId oldController, PlayerId newController)
        {
            if (entity.Kind == EntityKind.Organization && Player != null && newOwner == Player.Id) Queue(entity.Value);
        }

        private void Queue(int orgId)
        {
            if (!_pending.Contains(orgId)) _pending.Add(orgId);
        }
    }
}
