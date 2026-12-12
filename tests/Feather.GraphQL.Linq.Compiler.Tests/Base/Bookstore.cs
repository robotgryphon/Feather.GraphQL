namespace Feather.GraphQL.Linq.Compiler.Tests.Base;

/// <summary>
/// A bookstore's catalogue, as a client of its GraphQL API would model it.
/// </summary>
/// <remarks>
/// The model the scenario tests query. It is shaped the way a real schema usually is rather than
/// the way any one rule needs: an object member, a list of objects, a list of scalars, numbers of
/// more than one kind, and a date. The other models in this folder each isolate one rule; this one
/// is where the rules have to work together.
/// </remarks>
public class Book
{
    public string Isbn { get; set; } = "";
    public string Title { get; set; } = "";
    public decimal Price { get; set; }
    public int Pages { get; set; }
    public bool InPrint { get; set; }
    public DateTime Published { get; set; }
    public string Genre { get; set; } = "";
    public Author Author { get; set; } = new();
    public string[] Tags { get; set; } = [];
    public Review[] Reviews { get; set; } = [];
}

/// <inheritdoc cref="Book"/>
public class Author
{
    public string Name { get; set; } = "";
    public string Country { get; set; } = "";
}

/// <inheritdoc cref="Book"/>
public class Review
{
    public int Rating { get; set; }
    public string Reviewer { get; set; } = "";
}

/// <summary>The store's own filter input, whose shape is not the book's.</summary>
/// <remarks>The server takes an author's name directly, where the reply nests it.</remarks>
public class BookSearch
{
    public string? AuthorName { get; set; }
}

/// <summary>What a listing shows of one book: a type of the client's, not the graph's.</summary>
public sealed record BookCard(string Title, string Author, decimal Price);

/// <summary>A book with what its readers thought of it.</summary>
public sealed class BookRatings
{
    public string Title { get; set; } = "";
    public int[] Ratings { get; set; } = [];
}
