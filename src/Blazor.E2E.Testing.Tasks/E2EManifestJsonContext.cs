using System.Text.Json;
using System.Text.Json.Serialization;

namespace Blazor.E2E.Testing.Tasks;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(E2EManifestModel))]
internal partial class E2EManifestJsonContext : JsonSerializerContext
{
}
