using System.Text.Json.Serialization;

namespace Feather.GraphQL.AotSmoke;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CountriesData))]
public partial class SmokeContext : JsonSerializerContext;