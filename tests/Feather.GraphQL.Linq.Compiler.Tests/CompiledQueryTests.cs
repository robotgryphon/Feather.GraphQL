using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Compiler.Tests;

/// <summary>
/// What the compiler makes of a chain isolated to a <c>[GraphQLQuery]</c> method.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="CompiledDocumentTests"/> proves the compiled call sends the right bytes; these prove
/// which chains become one, and how the reply is read back and shaped. The distinction matters
/// because a chain that is not compiled is not run at all — nothing translates one at run time any
/// more — so the only way to tell a chain that was compiled from one that was quietly left alone
/// is to look at what came out.
/// </para>
/// <para>
/// Every declining case therefore asserts two things: that nothing was emitted, and that
/// <c>FGQL015</c> said why. An attribute that silently does nothing is the failure mode this
/// whole surface has to avoid.
/// </para>
/// </remarks>
[TestFixture]
public class CompiledQueryTests
{
    // ---- how a reply is read ------------------------------------------------------------------

    private static readonly string _suffix = "!";

    /// <summary>The helper the two cases above name, declared again in the snippet as each needs it.</summary>
    private static string Shout(string value) => value.ToUpperInvariant();
