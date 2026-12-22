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
/// <param name="Site">The operators written between the call and its terminal, when there are any.</param>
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
    bool Sends,
    CallSite? Site = null);

/// <summary>
/// Operators applied where a query method is called, before its terminal: the query they make of
/// the method's, and what has to be read at the call to send it.
/// </summary>
/// <remarks>
/// Each such call is a query of its own, since what it adds is written there and nowhere else. Its
/// operators are replaced too — they would otherwise run, over a queryable nothing can run — and
/// each passes on what the call site's lambdas captured, read out of the expression tree the C#
/// compiler builds for them.
/// </remarks>
/// <param name="Tree">The query, the method's chain with the call's operators applied.</param>
/// <param name="Declined">Why the call's operators cannot be compiled.</param>
/// <param name="Where">The first operator, where a decline is reported.</param>
/// <param name="Element">What the queryable the terminal is applied to holds.</param>
/// <param name="Operators">Each operator, in the order the call applies them.</param>
/// <param name="Values">The values read at the call, in the order the replacements keep them.</param>
internal sealed record CallSite(
    QueryTree? Tree,
    Decline? Declined,
    LocationInfo? Where,
    string Element,
    EquatableArray<SiteOperator> Operators,
    EquatableArray<SiteValue> Values);

/// <summary>One operator written at a call site, as its replacement declares it.</summary>
/// <param name="Site">The attribute that places the replacement.</param>
/// <param name="Name">The operator's name.</param>
/// <param name="Receiver">The queryable it is applied to, as the replacement declares it.</param>
/// <param name="Returns">What it returns.</param>
/// <param name="Element">What the queryable it returns holds.</param>
/// <param name="Parameters">Its parameters after the receiver, as the replacement declares them.</param>
/// <param name="Fills">The values this operator's arguments carry.</param>
internal sealed record SiteOperator(
    string Site,
    string Name,
    string Receiver,
    string Returns,
    string Element,
    string Parameters,
    EquatableArray<SiteFill> Fills);

/// <summary>Where one value read at a call site comes from.</summary>
/// <param name="Value">Its position among the call's values.</param>
/// <param name="Argument">The operator's parameter it is read from.</param>
/// <param name="Path">
/// The captured path inside that argument's lambda — a local, a parameter, a member read through one,
/// or a static under its type's name — or empty when the argument is itself the value.
/// </param>
internal sealed record SiteFill(int Value, string Argument, EquatableArray<string> Path);

/// <summary>One value read at a call site, as the terminal's replacement declares it.</summary>
/// <param name="Name">The local it is read into, which the document's variable is named after.</param>
/// <param name="Type">Its C# type.</param>
internal sealed record SiteValue(string Name, string Type);
