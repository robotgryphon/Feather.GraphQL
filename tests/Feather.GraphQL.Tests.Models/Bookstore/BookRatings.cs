namespace Feather.GraphQL.Tests.Models.Bookstore;

/// <summary>A book with what its readers thought of it.</summary>
public sealed class BookRatings
{
    public string Title { get; set; } = "";
    public int[] Ratings { get; set; } = [];
}