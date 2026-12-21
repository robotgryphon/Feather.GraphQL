using Feather.GraphQL.Linq.Compiler.Tree;

namespace Feather.GraphQL.Linq.Compiler.Emission;

/// <summary>
/// One <c>[GraphQLQuery]</c> method, as the generated code needs it: where it is declared, what it
/// takes, where it is sent — and the query its chain is, or why it cannot be compiled.
/// </summary>
/// <remarks>
/// What crosses from reading C# to writing it, alongside the <see cref="QueryTree"/> it carries,
/// and plain data for the same reason: compared by value, so a method nobody edited is one an
/// incremental generator can tell it does not have to write again.
/// </remarks>
/// <param name="Key">The method, uniquely: containing type and parameter types included.</param>
/// <param name="Name">Its name, which the generated types are named after.</param>
/// <param name="Where">Its name in the source, where a diagnostic about the whole method lands.</param>
/// <param name="Declined">Why the chain cannot be compiled under any terminal.</param>
/// <param name="Unsent">Why the type gives it nowhere to be sent.</param>
/// <param name="Owner">The declaring type, as generated code spells it.</param>
/// <param name="Namespace">The declaring type's namespace, or empty for the global one.</param>
/// <param name="Containers">The declarations that reopen the declaring type and those around it.</param>
/// <param name="Acceptor">The member the type's queries are sent through.</param>
/// <param name="AcceptorIsStatic">Whether that member is reached without an instance.</param>
/// <param name="IsStatic">Whether the method is.</param>
/// <param name="Element">What the queryable it returns holds.</param>
/// <param name="Parameters">Its parameters as a replacement declares them, defaults included.</param>
/// <param name="Arguments">Its parameters as values: their types and names.</param>
/// <param name="Usings">The imports its file had, which a copied projection may need.</param>
/// <param name="Tree">The query its chain is, when it is one.</param>
internal sealed record QueryMethod(
    string Key,
    string Name,
    LocationInfo? Where,
    Decline? Declined,
    Decline? Unsent,
    string Owner,
    string Namespace,
    EquatableArray<string> Containers,
    string Acceptor,
    bool AcceptorIsStatic,
    bool IsStatic,
    string Element,
    string Parameters,
    EquatableArray<Argument> Arguments,
    string Usings,
    QueryTree? Tree);

/// <summary>One parameter of a query method, as generated code declares and reads it.</summary>
internal sealed record Argument(string Type, string Name);

/// <summary>
/// One terminal applied straight to a call of an attributed method, and the two attributes
/// that replace them.
/// </summary>
/// <param name="Key">The method called.</param>
/// <param name="Terminal">The terminal's name, which is what its replacement is written for.</param>
/// <param name="Kind">What the terminal reduces the sequence to.</param>
/// <param name="SourceSite">Where the call to the method is.</param>
/// <param name="TerminalSite">Where the terminal is.</param>
/// <param name="TerminalAt">The terminal in the source, where a decline under it is reported.</param>
/// <param name="Returns">What the terminal returns, as its replacement has to declare it.</param>
/// <param name="Parameters">The terminal's parameters after its receiver, defaults included.</param>
/// <param name="CancellationToken">The parameter the token is passed in, or null.</param>
/// <param name="Sends">Whether the terminal sends the request, rather than handing back its document.</param>
internal sealed record CallPair(
    string Key,
    string Terminal,
    ResultKind Kind,
    string SourceSite,
    string TerminalSite,
    LocationInfo? TerminalAt,
    string Returns,
    string Parameters,
    string? CancellationToken,
    bool Sends);
