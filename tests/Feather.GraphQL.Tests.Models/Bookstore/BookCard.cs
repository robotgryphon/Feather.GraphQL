namespace Feather.GraphQL.Tests.Models.Bookstore;

/// <summary>What a listing shows of one book: a type of the client's, not the graph's.</summary>
public sealed record BookCard(string Title, string Author, decimal Price);