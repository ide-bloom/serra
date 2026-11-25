using System.Text.Json.Serialization;
using Serra.Core.Catalog;
using Serra.Core.Reporting;
using Serra.Core.Results;

namespace Serra.Core.Json;

/// <summary>Source-generated JSON metadata, so serialization works in the Native AOT CLI without reflection.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(CatalogDocument))]
[JsonSerializable(typeof(BaselineResult))]
[JsonSerializable(typeof(SearchResult))]
[JsonSerializable(typeof(TrialRun))]
[JsonSerializable(typeof(GuiReplayResult))]
[JsonSerializable(typeof(ReportDocument))]
public sealed partial class SerraJsonContext : JsonSerializerContext;
