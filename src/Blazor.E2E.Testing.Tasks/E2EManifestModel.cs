using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Blazor.E2E.Testing.Tasks;

internal class E2EManifestModel
{
    [JsonPropertyName("apps")]
    public Dictionary<string, E2EAppEntryModel> Apps { get; set; } = new();
}

internal class E2EAppEntryModel
{
    [JsonPropertyName("projectPath")]
    public string ProjectPath { get; set; } = "";

    [JsonPropertyName("publicUrl")]
    public string PublicUrl { get; set; } = "";

    [JsonPropertyName("published")]
    public E2EPublishedAppModel Published { get; set; }

    [JsonPropertyName("environmentVariables")]
    public Dictionary<string, string> EnvironmentVariables { get; set; } = new();
}

internal class E2EPublishedAppModel
{
    [JsonPropertyName("executable")]
    public string Executable { get; set; } = "";

    [JsonPropertyName("args")]
    public string Args { get; set; } = "";

    [JsonPropertyName("workingDirectory")]
    public string WorkingDirectory { get; set; } = "";
}
