using System.Text.Json.Serialization;

namespace Dusk.Core;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(Settings))]
[JsonSerializable(typeof(AppState))]
internal sealed partial class DuskJson : JsonSerializerContext
{
}
