namespace Feather.GraphQL.AotSmoke;

public class Country
{
    public string Name { get; set; } = "";
    public Continent Continent { get; set; } = new();
}