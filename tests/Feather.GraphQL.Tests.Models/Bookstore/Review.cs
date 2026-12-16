namespace Feather.GraphQL.Tests.Models.Bookstore;

/// <inheritdoc cref="Book"/>
public class Review
{
    public int Rating { get; set; }
    public string Reviewer { get; set; } = "";
    public ReviewSource Source { get; set; }
}