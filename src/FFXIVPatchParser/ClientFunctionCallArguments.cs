namespace FFXIVPatchParser;

public sealed record ClientCallArgument(string Symbol, string Kind, int Position, bool Instance = false)
{
    public static IReadOnlyList<ClientCallArgument> Verified { get; } =
    [
        new("BattleLog.AddActionLogMessage", "LogMessage", 1),
        new("BattleLog.AddLogMessage", "LogMessage", 1),
        new("BattleLog.AddLogMessage3Params", "LogMessage", 1),
        new("BattleLog.AddToScreenLogWithLogMessageId", "LogMessage", 3),
        new("AgentModule.GetAgentByInternalId", "AgentId", 2, Instance: true),
        new("StatusManager.HasStatus", "Status", 2, Instance: true),
        new("StatusManager.GetStatusIndex", "Status", 2, Instance: true),
        new("Character.HasStatus", "Status", 2, Instance: true)
    ];

    public bool Matches(string qualifiedName)
    {
        string name = qualifiedName.Replace("::", ".", StringComparison.Ordinal);
        return name == Symbol || name.EndsWith("." + Symbol, StringComparison.Ordinal);
    }
}
