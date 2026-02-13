using System.Text.Json.Serialization;

namespace Blazor.E2E.Testing.Infrastructure;

class E2EAppEntry
{
    [JsonPropertyName("projectPath")]
    public string? ProjectPath { get; set; }

    [JsonPropertyName("publicUrl")]
    public string? PublicUrl { get; set; }

    [JsonPropertyName("published")]
    public E2EPublishedApp? Published { get; set; }

    [JsonPropertyName("environmentVariables")]
    public Dictionary<string, string> EnvironmentVariables { get; set; } = new();
}
