using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using TunnelTree.App.Localization;
using TunnelTree.Core;

namespace TunnelTree.App.Views;

/// <summary>Formats and checks routing values without changing the stored rule model.</summary>
public static class RoutingValueText
{
    public static readonly (string Prefix, string Kind)[] ListPrefixes =
    [
        ("domain", "domain"),
        ("suffix", "domain_suffix"),
        ("domainSuffix", "domain_suffix"),
        ("domain_suffix", "domain_suffix"),
        ("ip", "ip_cidr"),
        ("ipCidr", "ip_cidr"),
        ("ip_cidr", "ip_cidr"),
        ("process", "process_name"),
        ("processName", "process_name"),
        ("process_name", "process_name"),
        ("path", "process_path"),
        ("processPath", "process_path"),
        ("process_path", "process_path")
    ];

    public static string[] Split(string? text) => VpnRoutingPlan.ValuesOf(text);

    public static string Lines(string? text) => string.Join('\n', Split(text));

    public static string Summary(string? text)
    {
        var values = Split(text);
        return values.Length switch
        {
            0 => "",
            1 => values[0],
            _ => LocalizationService.Format("Routing_ValuesCount", values.Length)
        };
    }

    public static string CanonicalPrefix(string kind) => kind switch
    {
        "domain" => "domain",
        "domain_suffix" => "suffix",
        "ip_cidr" => "ip",
        "process_name" => "process",
        "process_path" => "path",
        _ => kind
    };

    public static string? ValidateKind(string? kind, string? text, IReadOnlySet<string> nodeIds)
    {
        return TryParseRuleText(text, kind, nodeIds, out _, out _, out var error) ? null : error;
    }

    public static bool TryParseRuleText(string? text, string? selectedKind, IReadOnlySet<string> nodeIds,
        out string kind, out string values, out string error)
    {
        kind = selectedKind ?? "";
        values = "";
        error = "";
        if (!TryReadRuleLines(text, selectedKind, allowKindSwitch: true, nodeIds, out kind, out var parsed, out error))
            return false;
        values = string.Join('\n', parsed);
        return true;
    }

    public static bool TryCreateRules(string? text, string target, int firstPriority,
        IReadOnlySet<string> nodeIds, out VpnRouteRule[] rules, out string error) =>
        TryParseGroupText(text, target, firstPriority, nodeIds, out rules, out error);

    public static bool TryParseMixedList(string? text, IReadOnlySet<string> nodeIds,
        out List<(string Kind, string Value)> items, out string error)
    {
        items = [];
        error = "";
        var parsed = new List<(string Kind, string Value)>();
        string[] lines = SplitLines(text);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || IsComment(line)) continue;
            if (!TryReadEntry(line, out string? kind, out string value, out string detail))
            {
                error = LocalizationService.Format("Error_Line", i + 1, UiText.Message(detail));
                return false;
            }
            if (Check(kind, value, nodeIds) is string invalid)
            {
                error = LocalizationService.Format("Error_Line", i + 1, value + ": " + UiText.Message(invalid));
                return false;
            }
            parsed.Add((kind!, value));
        }
        if (parsed.Count == 0)
        {
            error = LocalizationService.Get("Error_PastePrefixed");
            return false;
        }
        items = parsed;
        return true;
    }

    public static bool IsSimpleGroup(IReadOnlyList<VpnRouteRule> rules)
    {
        if (rules.Count == 0) return true;
        string target = rules[0].Target;
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (!rule.Enabled || rule.Target != target || rule.Priority != (i + 1) * 10) return false;
            if (!kinds.Add(rule.Kind)) return false;
        }
        return true;
    }

    public static string FormatGroup(IReadOnlyList<VpnRouteRule> rules) =>
        IsSimpleGroup(rules) ? FormatSimpleGroup(rules) : FormatExtendedGroup(rules);

    public static string FormatSimpleGroup(IReadOnlyList<VpnRouteRule> rules)
    {
        var lines = new List<string>();
        foreach (var rule in rules)
        {
            string prefix = CanonicalPrefix(rule.Kind);
            foreach (var value in Split(rule.Values))
                lines.Add(prefix + ":" + value);
        }
        return string.Join('\n', lines);
    }

    public static string FormatExtendedGroup(IReadOnlyList<VpnRouteRule> rules)
    {
        var blocks = new List<string>();
        foreach (var rule in rules)
        {
            var lines = new List<string>
            {
                "# kind=" + rule.Kind +
                " priority=" + rule.Priority.ToString(CultureInfo.InvariantCulture) +
                " enabled=" + (rule.Enabled ? "true" : "false") +
                " target=" + rule.Target
            };
            string prefix = CanonicalPrefix(rule.Kind);
            foreach (var value in Split(rule.Values))
                lines.Add(prefix + ":" + value);
            blocks.Add(string.Join('\n', lines));
        }
        return string.Join("\n\n", blocks);
    }

    public static bool TryParseGroupText(string? text, string defaultTarget, int firstPriority,
        IReadOnlySet<string> nodeIds, out VpnRouteRule[] rules, out string error)
    {
        rules = [];
        error = "";
        if (!IsValidTarget(defaultTarget, nodeIds))
        {
            error = LocalizationService.Get("Error_ChooseExit");
            return false;
        }
        string[] lines = SplitLines(text);
        bool extended = lines.Any(line => IsRuleHeader(line.Trim()));
        return extended
            ? TryParseExtendedGroup(lines, defaultTarget, nodeIds, out rules, out error)
            : TryParseSimpleGroup(text, defaultTarget, firstPriority, nodeIds, out rules, out error);
    }

    public static VpnRouteRule[] CloneRules(IEnumerable<VpnRouteRule> rules) =>
        rules.Select(r => new VpnRouteRule(r.Kind, r.Values, r.Target, r.Priority, r.Enabled)).ToArray();

    public static bool SameRules(IReadOnlyList<VpnRouteRule> left, IReadOnlyList<VpnRouteRule> right)
    {
        if (left.Count != right.Count) return false;
        for (int i = 0; i < left.Count; i++)
        {
            if (left[i].Kind != right[i].Kind || left[i].Values != right[i].Values ||
                left[i].Target != right[i].Target || left[i].Priority != right[i].Priority ||
                left[i].Enabled != right[i].Enabled)
                return false;
        }
        return true;
    }

    private static bool TryParseSimpleGroup(string? text, string target, int firstPriority,
        IReadOnlySet<string> nodeIds, out VpnRouteRule[] rules, out string error)
    {
        rules = [];
        if (!TryParseMixedList(text, nodeIds, out var items, out error)) return false;
        var groups = new List<(string Kind, List<string> Values)>();
        foreach (var item in items)
        {
            int index = groups.FindIndex(g => g.Kind == item.Kind);
            if (index < 0)
            {
                groups.Add((item.Kind, [item.Value]));
                continue;
            }
            if (!groups[index].Values.Contains(item.Value, StringComparer.Ordinal))
                groups[index].Values.Add(item.Value);
        }
        var created = new VpnRouteRule[groups.Count];
        int priority = firstPriority < 0 ? 0 : firstPriority;
        for (int i = 0; i < groups.Count; i++)
        {
            created[i] = new VpnRouteRule(groups[i].Kind, string.Join('\n', groups[i].Values), target, priority);
            priority = priority > int.MaxValue - 10 ? int.MaxValue : priority + 10;
        }
        rules = created;
        return true;
    }

    private static bool TryParseExtendedGroup(string[] lines, string defaultTarget,
        IReadOnlySet<string> nodeIds, out VpnRouteRule[] rules, out string error)
    {
        rules = [];
        error = "";
        var created = new List<VpnRouteRule>();
        string? kind = null;
        string target = defaultTarget;
        int priority = 10;
        bool enabled = true;
        var values = new List<string>();
        int headerLine = 0;
        string flushError = "";

        bool Flush()
        {
            if (kind is null) return true;
            if (values.Count == 0)
            {
                flushError = LocalizationService.Format("Error_Line", headerLine, LocalizationService.Get("Error_RuleNoValues"));
                return false;
            }
            created.Add(new VpnRouteRule(kind, string.Join('\n', values), target, priority, enabled));
            values = [];
            return true;
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0) continue;
            if (IsRuleHeader(line))
            {
                if (!Flush()) { error = flushError; return false; }
                if (!TryReadHeader(line, defaultTarget, nodeIds, out kind, out priority, out enabled, out target, out var detail))
                {
                    error = LocalizationService.Format("Error_Line", i + 1, UiText.Message(detail));
                    return false;
                }
                headerLine = i + 1;
                continue;
            }
            if (IsComment(line)) continue;
            if (kind is null)
            {
                error = LocalizationService.Format("Error_Line", i + 1, LocalizationService.Get("Error_ValueBeforeHeader"));
                return false;
            }
            if (!TryReadRuleValue(line, kind, nodeIds, out string value, out var valueError))
            {
                error = LocalizationService.Format("Error_Line", i + 1, UiText.Message(valueError));
                return false;
            }
            if (!values.Contains(value, StringComparer.Ordinal)) values.Add(value);
        }
        if (!Flush()) { error = flushError; return false; }
        if (created.Count == 0)
        {
            error = LocalizationService.Get("Error_PasteRule");
            return false;
        }
        rules = created.ToArray();
        return true;
    }

    private static bool TryReadRuleLines(string? text, string? selectedKind, bool allowKindSwitch,
        IReadOnlySet<string> nodeIds, out string kind, out List<string> values, out string error)
    {
        kind = selectedKind ?? "";
        values = [];
        error = "";
        string[] lines = SplitLines(text);
        bool anyContent = false;
        string? detected = null;
        var parsed = new List<string>();
        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i].Trim();
            if (raw.Length == 0 || IsComment(raw)) continue;
            anyContent = true;
            foreach (var piece in Pieces(raw))
            {
                if (!TryReadRulePiece(piece, selectedKind, out string? pieceKind, out string value, out var detail))
                {
                    error = LocalizationService.Format("Error_Line", i + 1, UiText.Message(detail));
                    return false;
                }
                if (pieceKind is not null)
                {
                    if (detected is null) detected = pieceKind;
                    else if (!detected.Equals(pieceKind, StringComparison.Ordinal))
                    {
                        error = LocalizationService.Format("Error_Line", i + 1, LocalizationService.Get("Error_OneTypeOnly"));
                        return false;
                    }
                }
                if (Check(pieceKind ?? selectedKind, value, nodeIds) is string invalid)
                {
                    error = LocalizationService.Format("Error_Line", i + 1, value + ": " + UiText.Message(invalid));
                    return false;
                }
                if (!parsed.Contains(value, StringComparer.Ordinal)) parsed.Add(value);
            }
        }
        if (!anyContent || parsed.Count == 0)
        {
            error = LocalizationService.Get("Error_EnterValue");
            return false;
        }
        if (detected is not null)
        {
            if (!allowKindSwitch && selectedKind is not null &&
                !detected.Equals(selectedKind, StringComparison.Ordinal))
            {
                error = LocalizationService.Get("Error_PrefixTypeMismatch");
                return false;
            }
            kind = detected;
        }
        else if (string.IsNullOrWhiteSpace(selectedKind) || !VpnRoutingPlan.Kinds.Contains(selectedKind))
        {
            error = LocalizationService.Get("Error_ChooseRuleType");
            return false;
        }
        else kind = selectedKind;
        values = parsed;
        return true;
    }

    private static IEnumerable<string> Pieces(string line)
    {
        if (LooksPrefixed(line) || IsWindowsDrivePath(line))
        {
            yield return line;
            yield break;
        }
        foreach (var part in VpnRoutingPlan.ValuesOf(line))
            yield return part;
    }

    private static bool TryReadRulePiece(string piece, string? selectedKind, out string? kind, out string value, out string error)
    {
        kind = null;
        value = "";
        error = "";
        if (LooksPrefixed(piece) && !IsWindowsDrivePath(piece))
            return TryReadEntry(piece, out kind, out value, out error);
        if (string.IsNullOrWhiteSpace(selectedKind))
        {
            if (IsWindowsDrivePath(piece))
            {
                kind = "process_path";
                value = piece;
                return true;
            }
            error = LocalizationService.Get("Error_UsePrefixOrType");
            return false;
        }
        value = piece.Trim();
        if (value.Length == 0)
        {
            error = LocalizationService.Get("Error_ValueRequired");
            return false;
        }
        if (selectedKind == "ip_cidr") value = NormalizeIpCidr(value);
        return true;
    }

    private static bool TryReadRuleValue(string line, string headerKind, IReadOnlySet<string> nodeIds,
        out string value, out string error)
    {
        value = "";
        error = "";
        string? kind;
        if (LooksPrefixed(line) && !IsWindowsDrivePath(line))
        {
            if (!TryReadEntry(line, out kind, out value, out error)) return false;
            if (!headerKind.Equals(kind, StringComparison.Ordinal))
            {
                error = LocalizationService.Get("Error_ValueTypeHeader");
                return false;
            }
        }
        else
        {
            value = line.Trim();
            if (headerKind == "ip_cidr") value = NormalizeIpCidr(value);
            kind = headerKind;
        }
        if (Check(kind, value, nodeIds) is string invalid)
        {
            error = value + ": " + invalid;
            return false;
        }
        return true;
    }

    private static bool TryReadHeader(string line, string defaultTarget, IReadOnlySet<string> nodeIds,
        out string? kind, out int priority, out bool enabled, out string target, out string error)
    {
        kind = null;
        priority = 10;
        enabled = true;
        target = defaultTarget;
        error = "";
        string body = line.StartsWith('#') ? line[1..].Trim() : line;
        if (body.StartsWith("rule", StringComparison.OrdinalIgnoreCase))
            body = body[4..].Trim();
        if (body.Length == 0)
        {
            error = LocalizationService.Get("Error_RuleHeaderEmpty");
            return false;
        }
        foreach (var token in body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = token.IndexOf('=');
            if (eq <= 0 || eq == token.Length - 1)
            {
                error = LocalizationService.Get("Error_RuleHeaderKeyValue");
                return false;
            }
            string key = token[..eq].Trim();
            string raw = token[(eq + 1)..].Trim();
            if (key.Equals("kind", StringComparison.OrdinalIgnoreCase))
            {
                kind = KindOf(raw) ?? (VpnRoutingPlan.Kinds.Contains(raw) ? raw : null);
                if (kind is null)
                {
                    error = LocalizationService.Format("Error_UnknownKind", raw);
                    return false;
                }
            }
            else if (key.Equals("priority", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out priority) || priority < 0)
                {
                    error = LocalizationService.Get("Error_PriorityInteger");
                    return false;
                }
            }
            else if (key.Equals("enabled", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseEnabled(raw, out enabled))
                {
                    error = LocalizationService.Get("Error_EnabledBool");
                    return false;
                }
            }
            else if (key.Equals("target", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseTarget(raw, nodeIds, out target))
                {
                    error = LocalizationService.Format("Error_UnknownTarget", raw);
                    return false;
                }
            }
            else
            {
                error = LocalizationService.Format("Error_UnknownHeaderField", key);
                return false;
            }
        }
        if (kind is null)
        {
            error = LocalizationService.Get("Error_RuleHeaderKind");
            return false;
        }
        return true;
    }

    private static bool TryParseEnabled(string raw, out bool enabled)
    {
        enabled = true;
        if (raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("on", StringComparison.OrdinalIgnoreCase) || raw == "1")
            return true;
        if (raw.Equals("false", StringComparison.OrdinalIgnoreCase) || raw.Equals("no", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("off", StringComparison.OrdinalIgnoreCase) || raw == "0")
        {
            enabled = false;
            return true;
        }
        return false;
    }

    private static bool TryParseTarget(string raw, IReadOnlySet<string> nodeIds, out string target)
    {
        target = raw;
        if (raw.Equals(VpnRoutingPlan.Direct, StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("Direct", StringComparison.OrdinalIgnoreCase))
        {
            target = VpnRoutingPlan.Direct;
            return true;
        }
        if (raw.StartsWith(VpnRoutingPlan.NodePrefix, StringComparison.OrdinalIgnoreCase))
        {
            string id = raw[VpnRoutingPlan.NodePrefix.Length..];
            if (nodeIds.Contains(id))
            {
                target = VpnRoutingPlan.NodeTarget(id);
                return true;
            }
            return false;
        }
        if (nodeIds.Contains(raw))
        {
            target = VpnRoutingPlan.NodeTarget(raw);
            return true;
        }
        return false;
    }

    private static bool IsValidTarget(string? target, IReadOnlySet<string> nodeIds) =>
        target == VpnRoutingPlan.Direct ||
        (target is not null && target.StartsWith(VpnRoutingPlan.NodePrefix, StringComparison.Ordinal) &&
         nodeIds.Contains(target[VpnRoutingPlan.NodePrefix.Length..]));

    private static bool TryReadEntry(string line, out string? kind, out string value, out string error)
    {
        kind = null;
        value = "";
        error = "";
        // A drive-letter colon is part of a Windows path, not a list prefix.
        if (IsWindowsDrivePath(line))
        {
            kind = "process_path";
            value = line;
            return true;
        }
        int colon = line.IndexOf(':');
        if (colon <= 0)
        {
            error = LocalizationService.Get("Error_UseKnownPrefix");
            return false;
        }
        string prefix = line[..colon].Trim();
        value = line[(colon + 1)..].Trim();
        kind = KindOf(prefix);
        if (kind is null)
        {
            error = LocalizationService.Format("Error_UnknownPrefix", prefix);
            return false;
        }
        if (value.Length == 0)
        {
            error = LocalizationService.Format("Error_ValueAfterPrefix", prefix);
            return false;
        }
        if (kind == "ip_cidr") value = NormalizeIpCidr(value);
        return true;
    }

    private static bool LooksPrefixed(string line)
    {
        if (IsWindowsDrivePath(line)) return false;
        int colon = line.IndexOf(':');
        if (colon <= 0) return false;
        string prefix = line[..colon].Trim();
        return KindOf(prefix) is not null || prefix.All(ch => char.IsLetter(ch) || ch == '_');
    }

    private static bool IsRuleHeader(string line)
    {
        if (line.StartsWith("rule", StringComparison.OrdinalIgnoreCase) &&
            (line.Length == 4 || char.IsWhiteSpace(line[4])))
            return true;
        if (!line.StartsWith('#')) return false;
        string body = line[1..];
        return body.Contains("priority=", StringComparison.OrdinalIgnoreCase) ||
               body.Contains("kind=", StringComparison.OrdinalIgnoreCase) ||
               body.Contains("target=", StringComparison.OrdinalIgnoreCase) ||
               body.Contains("enabled=", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsComment(string line) =>
        line.StartsWith('#') && !IsRuleHeader(line);

    private static string[] SplitLines(string? text) =>
        (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    private static bool IsWindowsDrivePath(string line) =>
        line.Length >= 3 && char.IsAsciiLetter(line[0]) && line[1] == ':' &&
        (line[2] == '\\' || line[2] == '/');

    private static string NormalizeIpCidr(string value)
    {
        if (value.Contains('/')) return value;
        if (!IPAddress.TryParse(value, out var address)) return value;
        return value + (address.AddressFamily == AddressFamily.InterNetworkV6 ? "/128" : "/32");
    }

    private static string? KindOf(string prefix)
    {
        foreach (var item in ListPrefixes)
            if (prefix.Equals(item.Prefix, StringComparison.OrdinalIgnoreCase)) return item.Kind;
        return null;
    }

    private static string? Check(string? kind, string value, IReadOnlySet<string> nodeIds)
    {
        var plan = new VpnRoutingPlan(VpnRoutingPlan.Direct,
            [new VpnRouteGroup("check", 0, true, [new VpnRouteRule(kind ?? "", value, VpnRoutingPlan.Direct)])]);
        var errors = plan.Validate(nodeIds);
        return errors.Count == 0 ? null : errors[0].Message;
    }
}
