namespace FFXIVPatchParser;

public sealed record ClientCallArgument(string Symbol, string Kind, int Position, bool Instance = false)
{
    public static IReadOnlyList<ClientCallArgument> Verified { get; } =
    [
        new("ActionManager.GetActionParamValue", "ActionParam", 1),
        new("PlayerState.IsTraitUnlocked", "Trait", 2, Instance: true),
        new("RaptureLogModule.ShowLogMessage", "LogMessage", 2, Instance: true),
        new("RaptureLogModule.ShowLogMessageUInt", "LogMessage", 2, Instance: true),
        new("RaptureLogModule.ShowLogMessageUIntUInt", "LogMessage", 2, Instance: true),
        new("RaptureLogModule.ShowLogMessageUIntUIntUInt", "LogMessage", 2, Instance: true),
        new("RaptureLogModule.ShowLogMessageString", "LogMessage", 2, Instance: true),
        new("RaptureLogModule.ShowLogMessageTextParameters", "LogMessage", 2, Instance: true),
        new("RaptureLogModule.ShowLogMessageSourceObjectTargetObject", "LogMessage", 2, Instance: true),
        new("RaptureLogModule.ShowLogMessageSourceObjectTargetObjectTextParameters", "LogMessage", 2, Instance: true),
        new("RaptureLogModule.ShowLogMessageSourceTarget", "LogMessage", 2, Instance: true),
        new("RaptureLogModule.ShowLogMessageSourceTargetTextParameters", "LogMessage", 2, Instance: true),
        new("BattleLog.AddActionLogMessage", "LogMessage", 1),
        new("BattleLog.AddLogMessage", "LogMessage", 1),
        new("BattleLog.AddLogMessage3Params", "LogMessage", 1),
        new("BattleLog.AddToScreenLogWithLogMessageId", "LogMessage", 3),
        new("AgentModule.GetAgentByInternalId", "AgentId", 2, Instance: true),
        new("GameMain.ExecuteCommand", "ExecuteCommand", 1),
        new("Conditions.SetCondition", "Condition", 2, Instance: true),
        new("Conditions.HasPermission", "Permission", 2, Instance: true),
        new("Conditions.GetPermissionCondition", "Permission", 2, Instance: true),
        new("ConfigBase.GetConfigOption", "ConfigOption", 2, Instance: true),
        new("StatusManager.GetParamForStatus", "Status", 2, Instance: true),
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
