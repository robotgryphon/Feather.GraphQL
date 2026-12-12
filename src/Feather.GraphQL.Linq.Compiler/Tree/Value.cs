namespace Feather.GraphQL.Linq.Compiler.Tree;

/// <summary>
/// A value a query compares against or pages by, as the first pass resolved it.
/// </summary>
/// <remarks>
/// There are only two kinds, and the distinction is the one everything downstream turns on: a
/// value the compiler knows is part of the query and is written into it, and a value the caller
/// hands the method is a variable. Anything else — a local, a field, a call — is neither, and the
/// first pass declines it rather than producing a value at all.
/// </remarks>
internal abstract record Value;

/// <summary>
/// A value the compiler knows, already spelled both ways it can be written.
/// </summary>
/// <param name="Literal">As a GraphQL literal, for the document.</param>
/// <param name="Json">As JSON, for a payload that carries it.</param>
/// <param name="Number">Its value when it is a whole number, for a page size; null otherwise.</param>
internal sealed record Constant(string Literal, string Json, int? Number = null) : Value;

/// <summary>
/// A value the caller hands the method: a parameter, read where the call is.
/// </summary>
/// <param name="Name">The parameter, which is what the generated code reads it from.</param>
/// <param name="ClrType">Its C# type, as the generated code declares it.</param>
/// <param name="Scalar">
/// What the schema calls it, for declaring a variable of its own; null when that would be a guess.
/// </param>
internal sealed record Parameter(string Name, string ClrType, string? Scalar) : Value;
