namespace Feather.GraphQL.Tests.Models.Bookstore;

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