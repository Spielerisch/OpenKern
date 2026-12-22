using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenKern.Components.WorkspacesAndDefinitions.Themes.Contracts;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ThemePalette))]
[JsonSerializable(typeof(PublishedTheme))]
public partial class ThemeJson : JsonSerializerContext;
