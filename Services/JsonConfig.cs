using System.Text.Json;
using System.Text.Json.Serialization;

namespace SleepPrompt.Services;

/// <summary>Single source of JSON conventions: camelCase, indented, enums as strings.</summary>
public static class JsonConfig
{
	public static readonly JsonSerializerOptions Options = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		WriteIndented = true,
		Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	};
}
