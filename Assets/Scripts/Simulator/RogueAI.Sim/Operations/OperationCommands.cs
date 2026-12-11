namespace RogueAI.Sim
{
    /// <summary>Order an operation. RequesterOrgId 0 means "from me, to my own organization". Fails with a reason the UI can show.</summary>
    public sealed class CreateOperationCommand : ICommand
    {
        public string TemplateKey;
        public int ExecutorOrgId;
        public int RequesterOrgId;
        public EntityId Target;
        public bool AutoExecute;
    }

    /// <summary>Execute a Ready operation now. (Holding one is simply not executing it: it keeps its slot.)</summary>
    public sealed class ExecuteOperationCommand : ICommand { public int OperationId; }

    /// <summary>Cancel an operation that is Preparing or Ready. Resources paid so far return to the pool.</summary>
    public sealed class CancelOperationCommand : ICommand { public int OperationId; }

    /// <summary>Withdraw a request that has not been answered yet.</summary>
    public sealed class CancelRequestCommand : ICommand { public int RequestId; }

    internal static class OperationCommands
    {
        public static void Register(CommandBus bus)
        {
            bus.Register<CreateOperationCommand>((session, player, cmd) =>
                OperationSystem.CreateRequest(session, player.Id, cmd.TemplateKey, cmd.RequesterOrgId, cmd.ExecutorOrgId,
                                              cmd.Target, cmd.AutoExecute, OperationOrigin.Player, out string error)
                    ? CommandResult.Success
                    : CommandResult.Fail(error));

            bus.Register<ExecuteOperationCommand>((session, player, cmd) =>
            {
                if (!session.Data.Operations.Operations.TryGet(cmd.OperationId, out Operation op)) return CommandResult.Fail("No such operation");
                if (op.Issuer != player.Id) return CommandResult.Fail("That is not your operation");
                if (op.State != OperationState.Ready) return CommandResult.Fail("The operation is not ready");
                OperationSystem.BeginExecution(session, op.Id);
                return CommandResult.Success;
            });

            bus.Register<CancelOperationCommand>((session, player, cmd) =>
            {
                if (!session.Data.Operations.Operations.TryGet(cmd.OperationId, out Operation op)) return CommandResult.Fail("No such operation");
                bool yours = op.Issuer == player.Id
                             || session.Ownership.GetOwner(EntityId.Organization(op.ExecutorOrgId)) == player.Id;
                if (!yours) return CommandResult.Fail("That is not your operation");
                if (op.State != OperationState.Preparing && op.State != OperationState.Ready) return CommandResult.Fail("It can no longer be cancelled");
                OperationSystem.CancelOperation(session, op);
                return CommandResult.Success;
            });

            bus.Register<CancelRequestCommand>((session, player, cmd) =>
            {
                var requests = session.Data.Operations.Requests;
                if (!requests.TryGet(cmd.RequestId, out OperationRequest request)) return CommandResult.Fail("No such request");
                if (request.Issuer != player.Id) return CommandResult.Fail("That is not your request");
                if (request.Status != RequestStatus.Pending) return CommandResult.Fail("The request has already been answered");
                requests.Modify(cmd.RequestId, (ref OperationRequest r) => { r.Status = RequestStatus.Cancelled; });
                return CommandResult.Success;
            });
        }
    }
}
