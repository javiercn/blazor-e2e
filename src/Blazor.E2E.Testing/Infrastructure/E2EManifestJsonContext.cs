using System.Text.Json.Serialization;

namespace Blazor.E2E.Testing.Infrastructure;

[JsonSerializable(typeof(E2EManifest))]
internal partial class E2EManifestJsonContext : JsonSerializerContext
{
}
