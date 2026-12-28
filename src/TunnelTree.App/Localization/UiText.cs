using System;
using System.Collections.Generic;

namespace TunnelTree.App.Localization;

/// <summary>Maps known user-facing messages to resource keys. Unknown technical text is left unchanged.</summary>
public static class UiText
{
    private static readonly Dictionary<string, string> Exact = new(StringComparer.Ordinal)
    {
        ["Listen address must be loopback (127.0.0.1 or ::1)."] = "Error_ListenLoopback",
        ["Select proxy type."] = "Error_SelectProxyType",
        ["TUN interface name and addresses are required."] = "Error_TunNameAddresses",
        ["Configured engine path does not exist."] = "Error_EnginePathMissing",
        ["sing-box not found"] = "Error_SingBoxNotFound",
        ["Could not start sing-box."] = "Error_SingBoxStart",
        ["Version detection timed out."] = "Error_VersionTimeout",
        ["Cannot load catalog: "] = "Error_CannotLoadCatalog",
        ["Legacy connection catalog migrated. Old settings retained."] = "Status_LegacyMigrated",
        ["Configuration unavailable or profiles still active. Stop all profiles before changing settings."] = "Error_SettingsBlocked",
        ["Destination already contains a catalog. Select an empty data directory."] = "Error_DestinationCatalog",
        ["Stop the selected profile before editing it."] = "Hint_StopProfileBeforeEdit",
        ["Stop all active profiles using this connection before editing it."] = "Hint_StopProfilesUsingConnection",
        ["Invalid proxy port in settings."] = "Error_InvalidProxyPort",
        ["No available loopback port."] = "Error_NoLoopbackPort",
        ["Select sing-box in Settings."] = "Error_SelectSingBox",
        ["TUN requires administrator rights on Windows. Restart TunnelTree as administrator."] = "Error_TunAdmin",
        ["Stop all other profiles before starting TUN."] = "Error_StopOthersForTun",
        ["Traffic data unavailable."] = "Status_TrafficUnavailable",
        ["Traffic refresh failed."] = "Status_TrafficRefreshFailed",
        ["Connections snapshot is stale."] = "Status_ConnectionsStale",
        ["Could not copy connection details."] = "Error_CopyConnection",
        ["Could not copy log."] = "Error_CopyLog",
        ["In-memory log only"] = "Status_InMemoryLog",
        ["Not configured"] = "Status_NotConfigured",
        ["Not assigned"] = "Status_NotAssigned",
        ["Cannot start this profile."] = "Error_CannotStartProfile",
        ["Settings JSON must be an object."] = "Error_JsonObject",
        ["Duplicate JSON property."] = "Error_JsonDuplicate",
        ["tag and detour are generated from the connection tree; remove them from settings."] = "Error_TagDetourGenerated",
        ["Use the protocol selector to change type; JSON type must match the selected protocol."] = "Error_JsonTypeMismatch",
        ["JSON version must match the selected protocol variant."] = "Error_JsonVersionMismatch",
        ["Select a supported protocol. Existing settings have not been changed."] = "Error_SelectProtocol",
        ["WireGuard configuration is invalid."] = "Error_WireGuardInvalid",
        ["WireGuard keys, local addresses, peers or peer settings are invalid."] = "Error_WireGuardKeys",
        ["Connection name is required."] = "Error_ConnectionNameRequired",
        ["Clipboard contains no text."] = "Error_ClipboardEmpty",
        ["Multiple leaves require explicit routing."] = "Error_MultipleLeaves",
        ["Paste at least one prefixed value."] = "Error_PastePrefixed",
        ["Choose a valid exit (a node or Direct)."] = "Error_ChooseExit",
        ["Paste at least one rule."] = "Error_PasteRule",
        ["Enter at least one value."] = "Error_EnterValue",
        ["Prefix type does not match the selected rule type."] = "Error_PrefixTypeMismatch",
        ["Choose a rule type or use a prefix such as domain:, suffix:, ip:, process: or path:."] = "Error_ChooseRuleType",
        ["use a prefix or choose the rule type first."] = "Error_UsePrefixOrType",
        ["value is required."] = "Error_ValueRequired",
        ["value type does not match the rule header."] = "Error_ValueTypeHeader",
        ["rule header is empty."] = "Error_RuleHeaderEmpty",
        ["expected key=value in the rule header."] = "Error_RuleHeaderKeyValue",
        ["priority must be a non-negative integer."] = "Error_PriorityInteger",
        ["enabled must be true or false."] = "Error_EnabledBool",
        ["rule header requires kind=."] = "Error_RuleHeaderKind",
        ["use domain:, suffix:, ip:, process: or path: (Throne aliases such as processName: are accepted)."] = "Error_UseKnownPrefix",
        ["Тип значения не соответствует схеме."] = "Error_SchemaType",
        ["Значение отсутствует в списке enum."] = "Error_SchemaEnum",
        ["Значение должно совпадать с const."] = "Error_SchemaConst",
        ["Число выходит за поддерживаемый диапазон редактора."] = "Error_SchemaNumberRange",
        ["Число выходит за границы minimum/maximum."] = "Error_SchemaMinMax",
        ["Введите корректное JSON-значение."] = "Error_SchemaJson",
        ["Invalid local proxy port."] = "Error_InvalidProxyPort",
        ["No usable system DNS on the active underlay. Connect to a network or configure DNS manually."] = "Dns_NoneDetected",
        ["TUN DNS and bootstrap DNS must be non-loopback unicast IP addresses."] = "Error_TunDnsUnicast",
        ["At least one loopback inbound is required."] = "Error_LoopbackInbound",
        ["Only local loopback proxy inbounds are permitted in proxy mode."] = "Error_ProxyLoopbackOnly",
        ["System-mode and server VPN endpoints are not permitted."] = "Error_SystemEndpoints",
        ["TUN requires managed routing and DNS interception."] = "Error_TunManagedRouting",
        ["TUN requires explicit route configuration."] = "Error_TunExplicitRoute",
        ["A direct outbound cannot have a parent detour."] = "Error_DirectDetour"
    };

    public static string Message(string? message)
    {
        if (string.IsNullOrEmpty(message)) return message ?? "";
        if (Exact.TryGetValue(message, out string? key)) return LocalizationService.Get(key);
        if (message.StartsWith("Cannot load catalog: ", StringComparison.Ordinal))
            return LocalizationService.Get("Error_CannotLoadCatalog") + message["Cannot load catalog: ".Length..];
        if (message.StartsWith("Cannot load settings: ", StringComparison.Ordinal))
            return LocalizationService.Get("Error_CannotLoadSettings") + message["Cannot load settings: ".Length..];
        if (message.StartsWith("Invalid JSON (line ", StringComparison.Ordinal))
            return LocalizationService.Get("Error_InvalidJson") + message["Invalid JSON".Length..];
        if (message.StartsWith("Required field: ", StringComparison.Ordinal))
            return LocalizationService.Format("Error_RequiredField", message["Required field: ".Length..]);
        if (message.StartsWith("Line ", StringComparison.Ordinal))
            return LocalizeLineMessage(message);
        if (message.Contains(": expected a string.", StringComparison.Ordinal))
            return message.Replace(": expected a string.", ": " + LocalizationService.Get("Error_ExpectedString"), StringComparison.Ordinal);
        return message;
    }

    public static string Exception(Exception ex) => Message(ex.Message);

    private static string LocalizeLineMessage(string message)
    {
        int colon = message.IndexOf(':');
        if (colon < 0) return message;
        string prefix = message[..colon];
        if (!prefix.StartsWith("Line ", StringComparison.Ordinal) ||
            !int.TryParse(prefix.AsSpan(5), out int line))
            return message;
        string rest = message[(colon + 1)..].TrimStart();
        return LocalizationService.Format("Error_Line", line, Message(rest) == rest ? rest : Message(rest));
    }
}
