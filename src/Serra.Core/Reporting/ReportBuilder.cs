using System.Globalization;
using System.Net;
using System.Text;
using Serra.Core.Catalog;
using Serra.Core.Results;

namespace Serra.Core.Reporting;

/// <summary>The JSON report: the search result plus catalog context for every mitigation.</summary>
public sealed record ReportDocument(
    string App,
    string Executable,
    DateTimeOffset Generated,
    MachineInfo Machine,
    HardeningScore Score,
    IReadOnlyList<ReportMitigation> Mitigations,
    IReadOnlyList<string> FinalConfig,
    IReadOnlyList<string> Untested,
    bool BudgetExhausted,
    int ConfigurationsTested,
    int Runs,
    int BaselineRuns,
    int BaselineFailures);

/// <summary>One mitigation in the report.</summary>
public sealed record ReportMitigation(
    string Id,
    string Name,
    MitigationStatus Status,
    int Weight,
    string Method,
    string Rationale,
    string Compatibility,
    IReadOnlyList<string> Sources,
    IReadOnlyList<Evidence> Evidence);

/// <summary>Builds the HTML and JSON reports for a search result.</summary>
public static class ReportBuilder
{
    public static ReportDocument BuildDocument(SearchResult result, MitigationCatalog catalog, DateTimeOffset generated)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(catalog);
        var mitigations = result.Mitigations.Select(o =>
        {
            var m = catalog.TryGet(o.Id, out var found) ? found : null;
            return new ReportMitigation(o.Id, o.Name, o.Status, o.Weight, o.Method, m?.Rationale ?? string.Empty,
                m?.Compatibility ?? string.Empty, m?.Sources ?? [], o.Evidence);
        }).ToList();

        return new ReportDocument(result.App, result.Executable, generated, result.Machine, result.Score, mitigations,
            result.FinalConfig, result.Untested, result.BudgetExhausted, result.Verdicts.Count, result.Runs.Count,
            result.BaselineRuns, result.BaselineFailures);
    }

    public static string BuildHtml(SearchResult result, MitigationCatalog catalog, DateTimeOffset generated)
    {
        var doc = BuildDocument(result, catalog, generated);
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        sb.Append("<!doctype html>\n<html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.Append(inv, $"<title>Serra report: {H(doc.App)}</title>");
        sb.Append("<style>").Append(Css).Append("</style></head><body><main>");
        sb.Append(inv, $"<header><p class=\"eyebrow\">Serra hardening report</p><h1>{H(doc.App)}</h1>");
        sb.Append(inv, $"<p class=\"muted\">{H(doc.Executable)} &middot; {H(doc.Machine.Name)} &middot; Windows build {doc.Machine.Build}.{doc.Machine.Revision} ({H(doc.Machine.DisplayVersion)}, {H(doc.Machine.Architecture)}) &middot; generated {H(doc.Generated.ToString("u", inv))}</p></header>");

        sb.Append("<section class=\"tiles\">");
        Tile(sb, "Hardening score", string.Create(inv, $"{doc.Score.Percent:0.#}%"), string.Create(inv, $"{doc.Score.Achieved} of {doc.Score.Maximum} weight"));
        Tile(sb, "Enabled", doc.Mitigations.Count(m => m.Status == MitigationStatus.Enabled).ToString(inv), "mitigations proven compatible");
        Tile(sb, "Incompatible", doc.Mitigations.Count(m => m.Status == MitigationStatus.Incompatible).ToString(inv), "with evidence below");
        Tile(sb, "Trials", doc.Runs.ToString(inv), string.Create(inv, $"{doc.ConfigurationsTested} configurations, baseline {doc.BaselineFailures}/{doc.BaselineRuns} flaky"));
        sb.Append("</section>");

        if (!doc.Machine.Elevated)
        {
            sb.Append("<p class=\"note\">This search ran without elevation, so mitigations that exist only as per-image settings were not tested. They still count toward the maximum score.</p>");
        }

        if (doc.BudgetExhausted)
        {
            sb.Append(inv, $"<p class=\"note warn\">The time budget ran out. The configuration below is the best one proven so far; untested: {H(string.Join(", ", doc.Untested))}.</p>");
        }

        sb.Append("<h2>Mitigations</h2><table><thead><tr><th>Mitigation</th><th>Status</th><th>Weight</th><th>Applied as</th><th>Evidence</th></tr></thead><tbody>");
        foreach (var m in doc.Mitigations.OrderBy(m => m.Status).ThenByDescending(m => m.Weight))
        {
            sb.Append(inv, $"<tr><td><strong>{H(m.Name)}</strong><br><span class=\"muted\">{H(m.Id)}</span></td>");
            sb.Append(inv, $"<td><span class=\"badge {m.Status.ToString().ToLowerInvariant()}\">{H(m.Status.ToString())}</span></td>");
            sb.Append(inv, $"<td class=\"num\">{m.Weight}</td><td>{H(m.Method)}</td><td>");
            if (m.Evidence.Count == 0)
            {
                sb.Append("<span class=\"muted\">&mdash;</span>");
            }
            else
            {
                sb.Append("<ol class=\"evidence\">");
                foreach (var e in m.Evidence)
                {
                    sb.Append(inv, $"<li><span class=\"kind\">{H(e.Kind)}</span> {H(e.Detail)}");
                    if (e.TrialId is not null)
                    {
                        sb.Append(inv, $" <a href=\"#{H(e.TrialId)}\">{H(e.TrialId)}</a>");
                    }

                    sb.Append("</li>");
                }

                sb.Append("</ol>");
            }

            sb.Append("<details><summary>Why it matters</summary><p>").Append(H(m.Rationale)).Append("</p><p class=\"muted\">")
              .Append(H(m.Compatibility)).Append("</p>");
            foreach (var source in m.Sources)
            {
                sb.Append(inv, $"<a href=\"{H(source)}\">{H(source)}</a><br>");
            }

            sb.Append("</details></td></tr>");
        }

        sb.Append("</tbody></table>");

        sb.Append("<h2>Score breakdown</h2><table><thead><tr><th>Mitigation</th><th>Weight</th><th>Counted</th><th>Enabled</th><th>Rationale</th></tr></thead><tbody>");
        foreach (var line in doc.Score.Lines)
        {
            sb.Append(inv, $"<tr><td>{H(line.Id)}</td><td class=\"num\">{line.Weight}</td><td>{(line.Counted ? "yes" : "no (not possible here)")}</td><td>{(line.Enabled ? "yes" : "no")}</td><td class=\"muted\">{H(line.Rationale)}</td></tr>");
        }

        sb.Append("</tbody></table>");

        sb.Append("<h2>Trials</h2><table><thead><tr><th>Trial</th><th>Purpose</th><th>Configuration</th><th>Result</th><th>Details</th></tr></thead><tbody>");
        foreach (var run in result.Runs)
        {
            sb.Append(inv, $"<tr id=\"{H(run.Id)}\"><td>{H(run.Id)}</td><td>{H(run.Purpose)}</td><td>{H(string.Join(", ", run.Enforced))}");
            if (run.Audited.Count > 0)
            {
                sb.Append(inv, $"<br><span class=\"muted\">audit: {H(string.Join(", ", run.Audited))}</span>");
            }

            sb.Append(inv, $"</td><td><span class=\"badge {(run.Passed ? "enabled" : "incompatible")}\">{(run.Passed ? "pass" : "fail")}</span></td><td>");
            sb.Append(inv, $"{run.DurationMs:0} ms");
            if (run.ExitCode is { } code)
            {
                sb.Append(inv, $", exit {H(Platform.ExitCodes.Describe(code))}");
            }

            foreach (var v in run.Violations)
            {
                sb.Append(inv, $"<br>{H(v.Oracle)}: expected {H(v.Expected)}, got {H(v.Actual)}");
            }

            foreach (var e in run.Events)
            {
                sb.Append(inv, $"<br>event {e.EventId}{(e.IsAudit ? " (audit)" : string.Empty)}: {H(e.Detail)}");
            }

            sb.Append("</td></tr>");
        }

        sb.Append("</tbody></table>");
        sb.Append("<footer class=\"muted\">Generated by Serra. A workload only proves what it exercises.</footer></main></body></html>\n");
        return sb.ToString();
    }

    private static void Tile(StringBuilder sb, string label, string value, string caption) =>
        sb.Append(CultureInfo.InvariantCulture, $"<div class=\"tile\"><div class=\"label\">{H(label)}</div><div class=\"value\">{H(value)}</div><div class=\"muted\">{H(caption)}</div></div>");

    private static string H(string text) => WebUtility.HtmlEncode(text);

    private const string Css = """
        :root{--bg:#f7f7f5;--fg:#1d1d1b;--muted:#5f5f5a;--card:#ffffff;--line:#e2e1dc;--accent:#8a4b22;--ok:#1f7a45;--bad:#b3261e;--warn:#8a6d00;}
        @media (prefers-color-scheme:dark){:root{--bg:#161614;--fg:#ecebe6;--muted:#a3a29c;--card:#201f1d;--line:#34332f;--accent:#d08b5b;--ok:#5cc58a;--bad:#f2867d;--warn:#e0c25a;}}
        *{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--fg);font:15px/1.5 "Segoe UI Variable","Segoe UI",system-ui,sans-serif}
        main{max-width:1180px;margin:0 auto;padding:32px 16px}h1{margin:0 0 4px;font-size:30px}h2{margin-top:36px;font-size:20px}
        .eyebrow{margin:0;color:var(--accent);font-weight:600;letter-spacing:.06em;text-transform:uppercase;font-size:12px}.muted{color:var(--muted)}
        .tiles{display:grid;grid-template-columns:repeat(auto-fit,minmax(200px,1fr));gap:12px;margin:24px 0}
        .tile{background:var(--card);border:1px solid var(--line);border-radius:10px;padding:16px}.tile .label{color:var(--muted);font-size:13px}.tile .value{font-size:30px;font-weight:600}
        table{width:100%;border-collapse:collapse;background:var(--card);border:1px solid var(--line);border-radius:10px;overflow:hidden;display:block;overflow-x:auto}
        th,td{text-align:left;vertical-align:top;padding:10px 12px;border-bottom:1px solid var(--line)}th{font-size:13px;color:var(--muted);font-weight:600}.num{text-align:right}
        .badge{display:inline-block;padding:2px 8px;border-radius:999px;font-size:12px;font-weight:600;border:1px solid currentColor}
        .enabled{color:var(--ok)}.incompatible{color:var(--bad)}.blocked,.untested,.excluded{color:var(--warn)}.notapplicable{color:var(--muted)}
        .evidence{margin:0;padding-left:18px}.kind{font-weight:600}details{margin-top:6px}summary{cursor:pointer;color:var(--accent)}
        .note{background:var(--card);border-left:4px solid var(--accent);padding:10px 14px;border-radius:6px}.note.warn{border-left-color:var(--warn)}
        a{color:var(--accent)}footer{margin-top:40px}
        """;
}
