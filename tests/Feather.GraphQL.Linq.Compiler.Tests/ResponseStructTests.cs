using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Feather.GraphQL.Linq.Compiler.Tests;

/// <summary>
/// The structs a reply is modelled as, and the reader written over them.
/// </summary>
/// <remarks>
/// These assert on generated source, which is usually a brittle thing to do. It is worth it here
/// because the source <em>is</em> the product: what this emits has to compile in someone else's
/// assembly, read their reply correctly, and be legible enough that a person can check the second
/// claim by reading it. A test that only asserted the model would not notice if the code were
/// unreadable, and one that only ran the code would not notice if it stopped being reviewable.
/// </remarks>
[TestFixture]
public class ResponseStructTests
{