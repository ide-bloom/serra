using System.Globalization;
using System.Text;

namespace Serra.Core.Catalog;

/// <summary>Renders the catalog as Markdown. <c>docs/catalog.md</c> is this output; a test keeps them in sync.</summary>
public static class CatalogMarkdown
{
    public static string Render(MitigationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append("# Mitigation catalog\n\n");
        sb.Append("<!-- Generated from catalog/mitigations.json by `serra catalog --markdown`. Do not edit by hand. -->\n\n");
        sb.Append(inv, $"Serra's catalog has {catalog.All.Count} entries. They cover the rows of Microsoft's Exploit Protection table, ");
        sb.Append("split into individually testable options (for example CFG, CFG export suppression and strict CFG), plus hardware-enforced ");
        sb.Append("stack protection and its strict mode. Only mitigations that Exploit Protection XML can deploy are included; FSCTL system call ");
        sb.Append("blocking is left out because `Set-ProcessMitigation -PolicyFilePath` ignores it and `Get-ProcessMitigation` does not export it.\n\n");
        sb.Append("**Applied as** is how a search trial applies the mitigation: a *creation attribute* affects only the process Serra launches; ");
        sb.Append("a *per-image setting* is a temporary, journaled Image File Execution Options change and needs elevation.\n\n");
        sb.Append("| Mitigation | Id | Applied as | Audit | Weight | Min build | Bitness |\n|---|---|---|---|---|---|---|\n");
        foreach (var m in catalog.All)
        {
            var applied = m.Creation is null ? "per-image setting" : "creation attribute";
            var audit = m.Audit switch
            {
                { Predictive: true } a => $"yes (events {string.Join(", ", a.AuditEvents)})",
                { Supported: true } => "yes (no event; not predictive)",
                _ => "no",
            };
            sb.Append(inv, $"| {m.Name} | `{m.Id}` | {applied} | {audit} | {m.Weight} | {m.MinBuild} | {string.Join("/", m.Bitness)} |\n");
        }

        sb.Append('\n');
        foreach (var m in catalog.All)
        {
            sb.Append(inv, $"## {m.Name}\n\n");
            sb.Append(inv, $"- **Id:** `{m.Id}`\n");
            sb.Append(inv, $"- **What it does:** {m.Summary}\n");
            sb.Append(inv, $"- **Exploit Protection XML:** `<{m.Policy.Element} {m.Policy.Attribute}=\"true\" />`; cmdlet option `{m.Cmdlet}`\n");
            if (m.Creation is { } c)
            {
                sb.Append(inv, $"- **Creation attribute:** {c.Attribute}, word {c.Word}, mask `{c.Mask}`, bits `{c.Bits}`\n");
            }
            else
            {
                sb.Append("- **Creation attribute:** none; trials use a temporary per-image setting\n");
            }

            if (m.Audit is { Supported: true } a)
            {
                var how = a.Cmdlet is not null ? $"cmdlet option `{a.Cmdlet}`" : "creation audit attribute";
                if (a.Creation is not null && a.Cmdlet is not null)
                {
                    how += " or the creation audit attribute";
                }

                sb.Append(inv, $"- **Audit mode:** {how}; audit events {Events(a.AuditEvents)}, enforcement events {Events(a.EnforceEvents)}\n");
            }
            else
            {
                sb.Append(inv, $"- **Audit mode:** none{(m.EnforceEvents.Count > 0 ? $"; enforcement events {Events(m.EnforceEvents)}" : string.Empty)}\n");
            }

            if (m.Requires.Count > 0)
            {
                sb.Append(inv, $"- **Requires:** {string.Join(", ", m.Requires.Select(r => $"`{r}`"))}\n");
            }

            if (m.Conflicts.Count > 0)
            {
                sb.Append(inv, $"- **Conflicts with:** {string.Join(", ", m.Conflicts.Select(r => $"`{r}`"))}\n");
            }

            sb.Append(inv, $"- **Minimum build:** {m.MinBuild}; **bitness:** {string.Join("/", m.Bitness)}-bit{(m.Hardware == "cet" ? "; **hardware:** CPU shadow stack support" : string.Empty)}\n");
            sb.Append(inv, $"- **Weight:** {m.Weight}. {m.Rationale}\n");
            sb.Append(inv, $"- **Compatibility:** {m.Compatibility}\n");
            sb.Append("- **Sources:**\n");
            foreach (var s in m.Sources)
            {
                sb.Append(inv, $"  - <{s}>\n");
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    private static string Events(IReadOnlyList<int> events) => events.Count == 0 ? "none" : string.Join(", ", events);
}
