using System.Text.Json.Serialization;

namespace Blazor.E2E.Testing.Infrastructure;

class E2EPublishedApp
{
    [JsonPropertyName("executable")]
    public string Executable { get; set; } = "";

    [JsonPropertyName("args")]
    public string Args { get; set; } = "";

    [JsonPropertyName("workingDirectory")]
    public string WorkingDirectory { get; set; } = "";
}
