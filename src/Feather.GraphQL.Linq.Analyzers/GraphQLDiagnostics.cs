using Microsoft.CodeAnalysis;

namespace Feather.GraphQL.Linq.Analyzers;

/// <summary>
/// The compile-time half of the rule table the translator enforces at runtime.
/// </summary>
/// <remarks>
/// Same IDs, same meanings. A rule that can be decided from the source is decided here, where
/// it costs a red squiggle rather than an exception on the first request.
/// </remarks>
internal static class GraphQLDiagnostics
{
    private const string CATEGORY = "Feather.GraphQL";

    /// <summary>A projection of a member that has no scalar fields to select automatically.</summary>
    public static readonly DiagnosticDescriptor NeedsProjection = new(
        "FGQL014",
        "This field has nothing to select automatically",
        "'{0}' cannot be selected on its own: '{1}' has no scalar fields, and its nested ones are "
        + "not selected by default. Say what to take from it with a nested Select, or name the "
        + "fields with Include() once it lands.",
        CATEGORY,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Naming an object member selects that member's own scalar fields. A type with "
        + "none of them has nothing to contribute, and a GraphQL selection set cannot be empty.");

    /// <summary>A chain that names no Where, Take or Select, and so asks for every record.</summary>
    /// <remarks>
    /// A warning rather than an error, and the distinction is the rule's whole content: such a
    /// query is valid, runs, and fills in the queried type's scalar fields — which is sometimes
    /// exactly what was wanted. It is reported because it is far more often a forgotten
    /// predicate, and because the cost of the mistake is paid by the server rather than here.
    /// </remarks>
    public static readonly DiagnosticDescriptor Unbounded = new(
        "FGQL012",
        "This query asks for every record",
        "'{0}' has no Where, Take or Select, so it requests every record the field returns, with "
        + "every scalar field of '{1}' filled in. Add one of the three if that is not what you "
        + "meant.",
        CATEGORY,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A query with no predicate, no page and no projection fetches the whole "
        + "collection. That is a legitimate thing to ask for and runs as written, but it is more "
        + "often a predicate that was left off.");

    /// <summary>A chain marked for compilation that the compiler could not compile.</summary>
    /// <remarks>
    /// An error, because there is nothing left for a declined chain to fall back to. It was a
    /// warning while the runtime translation existed and the only consequence was the saving that
    /// did not happen; now the consequence is a query that cannot be sent at all. The message
    /// names the reason, because the fix is to change the chain — or to stop using a chain and
    /// write the query some other way.
    /// </remarks>
    public static readonly DiagnosticDescriptor NotCompiled = new(
        "FGQL015",
        "This query was not compiled",
        "'{0}' cannot be compiled: {1}. Change the chain so that it can be, or declare the query "
        + "as a document with [GraphQLQuery(\"...\")].",
        CATEGORY,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A compiled query is one whose document and payload the compiler can write "
        + "out in full. What it can write out is bounded, and a chain outside those bounds has "
        + "nowhere to go — there is no runtime translation behind it any more.");

    /// <summary>A declared query whose reply the compiler could not model.</summary>
    /// <remarks>
    /// An error rather than a warning, and that is the difference between this surface and the
    /// compiled one. A chain that cannot be compiled still has a body to run; a declared method
    /// has nothing but what the compiler writes for it, so a reply that cannot be read leaves the
    /// method with no implementation at all. Saying why here is better than letting the compiler
    /// report the missing half.
    /// </remarks>
    public static readonly DiagnosticDescriptor NotModelled = new(
        "FGQL016",
        "This query's reply cannot be read",
        "'{0}' cannot be implemented: {1}. Change the document or the return type.",
        CATEGORY,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A declared query is implemented by a reader written from its document and "
        + "its return type. Where the two do not describe a reply that can be read, there is "
        + "nothing to write and the method would be left unimplemented.");

    /// <summary>
    /// A chain written somewhere the compiler cannot replace it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A compiled query is a <c>[GraphQLQuery]</c> method whose call sites are replaced by what
    /// its chain compiles to. A chain written anywhere else has no call site to replace and no
    /// method to stand for it, so nothing can be printed for it at build time.
    /// </para>
    /// <para>
    /// An error, now that the runtime translation is gone. Such a chain used to run the slow way;
    /// it now composes against a provider that refuses, so the fault is worth finding at build
    /// time. The fix is to move the chain into a method and mark it — or to stop using a chain
    /// for this query and write it out.
    /// </para>
    /// </remarks>
    public static readonly DiagnosticDescriptor NotIsolated = new(
        "FGQL017",
        "This query cannot be compiled where it is written",
        "A query chain outside a [GraphQLQuery] method cannot be compiled, and nothing runs one. "
        + "Move it into a method marked [GraphQLQuery] that returns it.",
        CATEGORY,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The compiler writes a query out by replacing the calls to the method that "
        + "declares it. A chain that is not a method's body has no calls to replace.");

    /// <summary>
    /// A compiled chain reached other than by a terminal applied straight to a call of it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A chain's method returns the queryable, and what is compiled is the pair: the call, and the
    /// terminal awaiting it. Anything else reaches the method's real body — a queryable whose
    /// provider refuses to run — so it is worth its own rule, because nothing else would say
    /// anything until it threw.
    /// </para>
    /// <para>
    /// The forms it catches: the method used as a value; its result stored, returned or passed
    /// on; an operator applied between the call and the terminal, which the document was printed
    /// without; and a terminal given a predicate, which reads values the method does not take.
    /// </para>
    /// </remarks>
    public static readonly DiagnosticDescriptor NotInvoked = new(
        "FGQL018",
        "This compiled query is not run where it is called",
        "'{0}' is a [GraphQLQuery] chain, and only an async terminal applied directly to a call of "
        + "it is compiled: {1}",
        CATEGORY,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A compiled chain replaces the call to its method and the terminal awaiting "
        + "it, together. Composing the result further, storing it, or reaching the method some "
        + "other way leaves a queryable that nothing can run.");

    /// <summary>A query whose type does not say where it is sent.</summary>
    /// <remarks>
    /// <para>
    /// The compiler writes a query's request but not its transport: it hands the request to the
    /// type's <c>[GraphQLQueryAcceptor]</c>, through an extension method a provider declares for
    /// the acceptor's type. Each part of that has a way to be missing, and each is named here
    /// rather than left to surface as an error in generated code.
    /// </para>
    /// </remarks>
    public static readonly DiagnosticDescriptor NotSent = new(
        "FGQL020",
        "This query has nowhere to be sent",
        "'{0}' cannot be sent: {1}",
        CATEGORY,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A [GraphQLQuery] is sent through the [GraphQLQueryAcceptor] of the partial type "
        + "that declares it, and a provider has to connect that acceptor's type to a transport.");
}