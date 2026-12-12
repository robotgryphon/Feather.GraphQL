using Feather.GraphQL.Linq.Filtering;
using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Compiler.Tests;

/// <summary>
/// The documents and variables compiled chains send, written with <see cref="CompiledQuery"/>.
/// </summary>
/// <remarks>
/// <para>
/// What is asserted here is what went to the acceptor — the document and the variables read back
/// out of the body the generated code wrote — rather than the code that wrote it. Two requests
/// that say the same thing to a server are the same request, however differently they were built.
/// </para>
/// <para>
/// The rule most of these cases turn on: a value known where the chain is written goes into the
/// document, and a value the caller hands the method is a variable. Which operator asked for it
/// does not matter; where it comes from does.
/// </para>
/// </remarks>
[TestFixture]
public class CompiledDocumentTests
{
    private const string PageInfo = "pageInfo { startCursor endCursor hasNextPage hasPreviousPage }";

    /// <summary>A member of the method's type, which a chain names by its bare name.</summary>
    private const int PageSize = 25;

    private static readonly string _name = "x";
