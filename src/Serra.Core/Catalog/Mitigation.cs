using System.Globalization;
using System.Text.Json.Serialization;

namespace Serra.Core.Catalog;

/// <summary>The process-creation attribute a mitigation's bits belong to.</summary>
public enum CreationAttributeKind
{
    /// <summary><c>PROC_THREAD_ATTRIBUTE_MITIGATION_POLICY</c> (two 64-bit policy words).</summary>
    MitigationPolicy,

    /// <summary><c>PROC_THREAD_ATTRIBUTE_CHILD_PROCESS_POLICY</c> (a 32-bit flag word).</summary>
    ChildProcessPolicy,

    /// <summary><c>PROC_THREAD_ATTRIBUTE_MITIGATION_AUDIT_POLICY</c> (two 64-bit audit words).</summary>
    MitigationAuditPolicy,
}

/// <summary>How a trial applies a mitigation to the process it launches.</summary>
public enum TrialMethod
{
    /// <summary>Applied with a process-creation attribute; nothing on the machine changes.</summary>
    CreationAttribute,

    /// <summary>Applied as a temporary, journaled per-image setting (requires elevation).</summary>
    ImageSetting,
}

/// <summary>
/// The bits a mitigation sets in one process-creation attribute word. Several mitigations can share a
/// field (for example CFG and CFG export suppression both live in the CFG field), so the mask
/// identifies the field and <see cref="Bits"/> the value written into it.
/// </summary>
public sealed record CreationBits(
    [property: JsonConverter(typeof(JsonStringEnumConverter<CreationAttributeKind>))] CreationAttributeKind Attribute,
    int Word,
    string Mask,
    string Bits)
{
    /// <summary>The field mask as a number.</summary>
    [JsonIgnore]
    public ulong MaskValue => ParseHex(Mask);

    /// <summary>The value written into the field, already shifted into position.</summary>
    [JsonIgnore]
    public ulong BitsValue => ParseHex(Bits);

    internal static ulong ParseHex(string text)
    {
        var span = text.AsSpan().Trim();
        if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            span = span[2..];
        }

        return ulong.Parse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }
}

/// <summary>Where a mitigation lives in Microsoft's Exploit Protection XML.</summary>
public sealed record PolicyLocation(string Element, string Attribute);

/// <summary>Audit-mode support and the Security-Mitigations events that report a mitigation.</summary>
public sealed record AuditSpec(
    string? Cmdlet,
    string? PolicyAttribute,
    CreationBits? Creation,
    IReadOnlyList<int> AuditEvents,
    IReadOnlyList<int> EnforceEvents)
{
    /// <summary>True when Windows offers an audit mode for the mitigation.</summary>
    [JsonIgnore]
    public bool Supported => Cmdlet is not null || Creation is not null;

    /// <summary>True when an audit run can predict breakage, which needs both a mode and an event.</summary>
    [JsonIgnore]
    public bool Predictive => Supported && AuditEvents.Count > 0;
}

/// <summary>One entry of the data-driven mitigation catalog (<c>catalog/mitigations.json</c>).</summary>
public sealed record Mitigation(
    string Id,
    string Name,
    string Summary,
    PolicyLocation Policy,
    string Cmdlet,
    CreationBits? Creation,
    AuditSpec? Audit,
    IReadOnlyList<string> Requires,
    IReadOnlyList<string> Conflicts,
    int MinBuild,
    IReadOnlyList<int> Bitness,
    string? Hardware,
    int Weight,
    string Rationale,
    string Compatibility,
    IReadOnlyList<string> Sources)
{
    /// <summary>The method a trial uses when it is free to choose.</summary>
    [JsonIgnore]
    public TrialMethod PreferredMethod => Creation is null ? TrialMethod.ImageSetting : TrialMethod.CreationAttribute;

    /// <summary>Event IDs that mean this mitigation blocked something.</summary>
    [JsonIgnore]
    public IReadOnlyList<int> EnforceEvents => Audit?.EnforceEvents ?? [];

    /// <summary>Event IDs that mean this mitigation would have blocked something in audit mode.</summary>
    [JsonIgnore]
    public IReadOnlyList<int> AuditEvents => Audit?.AuditEvents ?? [];
}

/// <summary>The serialized catalog document.</summary>
public sealed record CatalogDocument(int SchemaVersion, string? GeneratedFrom, IReadOnlyList<Mitigation> Mitigations);
