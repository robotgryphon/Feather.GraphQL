namespace Feather.GraphQL.Tests.Models.Bookstore;

/// <summary>The store's own filter input, whose shape is not the book's.</summary>
/// <remarks>The server takes an author's name directly, where the reply nests it.</remarks>
public class BookSearch
{
    public string? AuthorName { get; set; }
}