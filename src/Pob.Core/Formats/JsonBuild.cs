using System.Text.Json.Nodes;

namespace Pob.Core.Formats;

/// <summary>Small helpers for building PoB JSON objects.</summary>
internal static class JsonBuild
{
    /// <summary>Starts an object with <c>v</c> and <c>typ</c>.</summary>
    public static JsonObject Document(string typ) => new() { ["v"] = ProtocolVersion.Current, ["typ"] = typ };

    /// <summary>Builds an array of strings.</summary>
    public static JsonArray Strings(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode?)v)]);

    /// <summary>Builds an array of objects.</summary>
    public static JsonArray Objects(IEnumerable<JsonObject> values) => new([.. values]);
}
