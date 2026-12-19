using System.Text.RegularExpressions;

namespace rna.Authorization.Application.Management.Audit;

/// <summary>One property of a saved record, read from EF's change view (AuditEntry.MetaData).</summary>
public sealed record AuditProperty(string Name, string Value, string? Old)
{
    public bool Changed => Old is not null;
}

/// <summary>
/// Reads EF's change-tracker view (MetaData) the way the Inventory's activity report does (AuditChange), and keeps
/// every property so the names behind ids can be looked up.
/// </summary>
public sealed partial class AuditChange
{
    [GeneratedRegex(@"^(?<entity>\S+)\s*\{(?<key>[^}]*)\}")]
    private static partial Regex Header();

    [GeneratedRegex(@"^\s+(?<name>\w+): (?<value>.*?)(?<flags>(?: PK| FK| Unchanged| Temporary)*)(?: Modified Originally (?<old>.*))?$")]
    private static partial Regex Property();

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex WordBreak();

    private static readonly string[] Labels = ["Name", "FullName", "UserName", "Title", "Description", "Reference"];

    public string? Key { get; private init; }
    public List<AuditProperty> Properties { get; private init; } = [];
    public IEnumerable<AuditProperty> Changes => Properties.Where(p => p.Changed);

    public string? Value(string name) => Properties.FirstOrDefault(p => p.Name == name)?.Value;
    public AuditProperty? Find(string name) => Properties.FirstOrDefault(p => p.Name == name);

    /// <summary>The record's name, or its key ("#12").</summary>
    public string? Reference =>
        Labels.Select(Value).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v) && v != Blank)
        ?? (string.IsNullOrEmpty(Key) ? null : Key.StartsWith("Id: ") ? "#" + Key[4..] : Key);

    public const string Blank = "(blank)";

    public static AuditChange Parse(string? metaData)
    {
        if (string.IsNullOrWhiteSpace(metaData)) return new AuditChange();
        var lines = metaData.Replace("\r", "").Split('\n');
        var head = Header().Match(lines[0]);
        var key = head.Success ? head.Groups["key"].Value.Trim() : null;
        if (key is not null && key.Contains(": -")) key = null; // temporary key of an unsaved row

        var properties = new List<AuditProperty>();
        foreach (var line in lines.Skip(1))
        {
            var m = Property().Match(line);
            if (!m.Success || line.StartsWith("    ")) continue; // deeper lines are navigations
            var name = m.Groups["name"].Value;
            if (properties.Any(p => p.Name == name)) continue;
            properties.Add(new AuditProperty(name, Clean(m.Groups["value"].Value), m.Groups["old"].Success ? Clean(m.Groups["old"].Value) : null));
        }
        return new AuditChange { Key = key, Properties = properties };
    }

    public static string Clean(string value)
    {
        value = value.Trim();
        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'') value = value[1..^1];
        if (value == "<null>" || value.Length == 0) return Blank;
        return value.Length > 80 ? value[..77] + "..." : value;
    }

    /// <summary>"DocumentCategory" becomes "Document category".</summary>
    public static string Words(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "(Unknown)";
        var words = WordBreak().Replace(name, " ");
        return words.Length <= 1 ? words : words[0] + words[1..].ToLowerInvariant();
    }

    /// <summary>"GET http://host:42741/inventory/User?page=1" becomes "GET /inventory/User".</summary>
    public static string? RequestPathShort(string? requestPath)
    {
        if (string.IsNullOrWhiteSpace(requestPath)) return null;
        var m = Regex.Match(requestPath, @"^(?<verb>\w+)\s+(?:https?://[^/]+)?(?<path>[^?#]*)");
        return m.Success ? $"{m.Groups["verb"].Value} {m.Groups["path"].Value}" : requestPath;
    }

    /// <summary>What a read loaded, from its MetaData ("  Role: 2 loaded" lines).</summary>
    public static string? LoadedSummary(string? metaData)
    {
        if (string.IsNullOrWhiteSpace(metaData)) return null;
        var loaded = Regex.Matches(metaData, @"^\s{2}(?<name>\w+): (?<count>\d+) loaded", RegexOptions.Multiline)
            .Select(m => $"{Words(m.Groups["name"].Value)}: {m.Groups["count"].Value} loaded")
            .ToList();
        return loaded.Count > 0 ? string.Join(", ", loaded) : "Query (no records loaded)";
    }
}
