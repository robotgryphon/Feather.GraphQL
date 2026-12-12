using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Feather.GraphQL.Linq.Analyzers;

/// <summary>
/// Compiles a <c>[GraphQLQuery]</c> method's chain into the request it stands for, and replaces
/// every terminal applied to a call of it with that request.
/// </summary>
/// <remarks>
/// <para>
/// The method is the source: its body is the chain, it returns the queryable, and its parameters
/// are the only values the chain may read. The terminal is the caller's, written where the method
/// is called — <c>ByCode(code).FirstAsync(token)</c> — and the pair is what is compiled. The values
/// are the call's arguments, known where the call is, so nothing is composed and nothing has to be
/// read back out of a tree at run time, because there is no tree.
/// </para>
/// <para>
/// Both halves are intercepted. The call is replaced by one that keeps its arguments and runs
/// nothing — the chain's own body would build the tree this exists to avoid — and the terminal by
/// one that writes the request from those arguments. A call reached any other way runs the real
/// body, which builds a queryable nothing can run; <c>FGQL018</c> says so where that happens.
/// </para>
/// <para>
/// Where the request goes is not this generator's business. It is handed to the declaring type's
/// <c>[GraphQLQueryAcceptor]</c> through a method this adds to the type, and the acceptor's
/// provider sends it. Nothing here names a transport.
/// </para>
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class CompiledQueryGenerator : IIncrementalGenerator
{
    private const string Attribute = "Feather.GraphQL.GraphQLQueryAttribute";
    private const string EndCursor = "Feather.GraphQL.EndCursorAttribute";
    private const string StartCursor = "Feather.GraphQL.StartCursorAttribute";
    private const string Token = "global::System.Threading.CancellationToken";
    private const string Queryable = "global::System.Linq.IQueryable<T>";
    private const string AsyncExtensions = "Feather.GraphQL.Linq.Query.GraphQLAsyncQueryableExtensions";

    /// <summary>What the method the generator adds to a type to send its queries is called.</summary>
    private const string Sender = "__SendGraphQL";

    /// <summary>
    /// One attributed method: the chain it holds, read once for every terminal a caller could
    /// apply to it — or why it cannot be compiled at all.
    /// </summary>
    /// <remarks>
    /// <c>Declined</c> is about the chain and <c>Unsent</c> about where it would go; either one
    /// means nothing is written. A variant may decline on its own — <c>ToPageAsync</c> over a chain
    /// that does not page by cursor — and is reported only where a caller asks for it.
    /// </remarks>
    private sealed record Source(
        string Key,
        string Name,
        Location? Where,
        string? Declined,
        Location? DeclinedAt,
        string? Unsent,
        Location? UnsentAt,
        string Owner,
        string Namespace,
        ImmutableArray<string> Containers,
        string Acceptor,
        bool AcceptorIsStatic,
        bool IsStatic,
        string Element,
        string Parameters,
        ImmutableArray<(string Type, string Name)> Arguments,
        string Usings,
        ImmutableArray<Variant> Variants);

    /// <summary>The chain with one terminal applied: the request it posts and how it reads the reply.</summary>
    /// <remarks>
    /// <c>Read</c> is the reader the reply's shape calls for; <c>Result</c> turns what was read
    /// into what the terminal promised. <c>Payload</c> holds one part per variable the document
    /// declared, in its numbering, and <c>Holes</c> the values those parts wait for, in the order
    /// they are written.
    /// </remarks>
    private sealed record Variant(
        ResultKind Kind,
        string? Declined,
        Location? DeclinedAt,
        string Result,
        Reader Read,
        ReplyShape Shape,
        string Document,
        ImmutableArray<PayloadPart> Payload,
        ImmutableArray<(string Type, string Binding, FilterRepeat? Each)> Holes,
        string? Shaper,
        string ShaperParameter,
        string ShapedRows,
        ResponseStructWriter.Model? Reply);

    /// <summary>How a reply is read, which its root field's shape decides.</summary>
    /// <remarks>
    /// A plain field answers with the rows; a paged one wraps them in <c>items</c> or
    /// <c>nodes</c>; a count asks the wrapper for <c>totalCount</c> and gets no rows at all.
    /// </remarks>
    private enum Reader { Root, Page, Count, CursorPage }

    /// <summary>The code that writes one variable's value into the payload.</summary>
    private readonly record struct PayloadPart(string Name, ImmutableArray<FilterStep> Steps);

    /// <summary>
    /// One terminal applied straight to a call of an attributed method, and the two attributes
    /// that replace them.
    /// </summary>
    /// <param name="Key">The method called.</param>
    /// <param name="Terminal">The terminal's name, which is what its replacement is written for.</param>
    /// <param name="Kind">What the terminal reduces the sequence to.</param>
    /// <param name="SourceSite">Where the call to the method is.</param>
    /// <param name="TerminalSite">Where the terminal is.</param>
    /// <param name="Returns">What the terminal returns, as its replacement has to declare it.</param>
    /// <param name="Parameters">The terminal's parameters after its receiver, defaults included.</param>
    /// <param name="CancellationToken">The parameter the token is passed in, or null.</param>
    private sealed record Pair(
        string Key,
        string Terminal,
        ResultKind Kind,
        string SourceSite,
        string TerminalSite,
        string Returns,
        string Parameters,
        string? CancellationToken);

    /// <summary>Every terminal a caller can apply, and what each reduces the sequence to.</summary>
    private static readonly Dictionary<string, ResultKind> _terminals = new(StringComparer.Ordinal)
    {
        ["ToArrayAsync"] = ResultKind.Sequence,
        ["ToListAsync"] = ResultKind.Sequence,
        ["FirstAsync"] = ResultKind.First,
        ["FirstOrDefaultAsync"] = ResultKind.FirstOrDefault,
        ["SingleAsync"] = ResultKind.Single,
        ["SingleOrDefaultAsync"] = ResultKind.SingleOrDefault,
        ["LastAsync"] = ResultKind.Last,
        ["LastOrDefaultAsync"] = ResultKind.LastOrDefault,
        ["AnyAsync"] = ResultKind.Any,
        ["CountAsync"] = ResultKind.Count,
        ["LongCountAsync"] = ResultKind.LongCount,
        ["ToPageAsync"] = ResultKind.Page
    };

    private static readonly ResultKind[] _kinds =
    [
        ResultKind.Sequence, ResultKind.First, ResultKind.FirstOrDefault, ResultKind.Single,
        ResultKind.SingleOrDefault, ResultKind.Last, ResultKind.LastOrDefault, ResultKind.Any,
        ResultKind.Count, ResultKind.LongCount, ResultKind.Page
    ];

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var sources = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                Attribute,
                static (node, _) => node is MethodDeclarationSyntax,
                static (context, token) => Describe(context, token))
            .Where(static x => x is not null)
            .Collect();

        // Every terminal in the compilation has to be looked at, since which method is attributed
        // is not visible in syntax. What is visible is the shape of the pair: a call to a member,
        // made on the result of another call.
        var pairs = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => node is InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax
                    {
                        Expression: InvocationExpressionSyntax,
                        Name: IdentifierNameSyntax { Identifier.ValueText: var name }
                    }
                } && _terminals.ContainsKey(name),
                static (context, token) => Call(context, token))
            .Where(static x => x is not null)
            .Collect();

        context.RegisterSourceOutput(
            sources.Combine(pairs),
            static (context, found) => Emit(context, found.Left!, found.Right!));
    }

    /// <summary>Reads one attributed method, down to the strings its replacements are written from.</summary>
    private static Source? Describe(GeneratorAttributeSyntaxContext context, CancellationToken token)
    {
        if (context.TargetSymbol is not IMethodSymbol method
            || context.TargetNode is not MethodDeclarationSyntax declaration)
            return null;

        // A document was given, so the query is written as one and the other generator writes it.
        if (Document(context.Attributes[0]) is not null)
            return null;

        var model = context.SemanticModel;
        string key = method.OriginalDefinition.ToDisplayString(_key);
        var where = declaration.Identifier.GetLocation();

        // A decline names the part of the chain it is about wherever there is one to name: the
        // diagnostic is reported against that syntax rather than against the method's name, which
        // is what makes a refusal something to go and look at rather than something to puzzle out.
        Source Declined(string reason, Location? at = null)
            => new(key, method.Name, where, reason, at, null, null, "", "", [], "", false,
                method.IsStatic, "", "", [], "", []);

        Source Refused(Refusal? refusal, string otherwise)
            => Declined(refusal?.Reason ?? otherwise, refusal?.Where);

        if (method.IsGenericMethod || method.PartialImplementationPart is not null)
            return Declined("a compiled query is a plain method, with the chain as its body");

        // The terminal is the caller's, so the method hands back what the chain built. One that
        // awaits its own terminal is the shape this surface used to have, and saying so is kinder
        // than saying only that the type is wrong.
        if (method.ReturnType is not INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } returned
            || returned.ConstructedFrom.ToDisplayString(_qualified) != Queryable)
        {
            return Declined(
                "a chain's method returns the IQueryable<T> it builds, and its terminal is applied "
                + "where the method is called — ByCode(code).FirstAsync(token)");
        }

        // The body has to be one expression. A method whose body is a sequence of statements does
        // something besides describe a query, and the something would be silently skipped — the
        // call this replaces is the call that would have run it.
        if (Chain(declaration) is not { } body)
            return Declined("its body is more than the chain it stands for");

        // One entry point, so there is one chain and no question which one the method is about.
        var entries = declaration.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(call => model.GetSymbolInfo(call, token).Symbol is IMethodSymbol origin
                && EntryPoints.IsEntryPoint(origin))
            .ToList();

        if (entries.Count != 1
            || model.GetSymbolInfo(entries[0], token).Symbol is not IMethodSymbol entryPoint)
            return Declined("its body does not hold exactly one query");

        var unread = new Refusals();

        if (QueryChainReader.ReadSource(entries[0], entryPoint, body, model, token, unread) is not { } facts)
            return Refused(unread.First, "its chain could not be read as one query that is the whole of its body");

        // The cursors a cursor-paged query starts from are the method's own parameters.
        if (Cursors(method, facts) is { } cursorProblem)
            return Declined(cursorProblem);

        // The operation names inside a filter are the dialect's, and the ones written here are
        // the default provider's.
        if (facts.SetsFilterProvider && facts.HasFilter)
            return Declined("its options name a filter dialect other than the one this writes");

        if (facts.HasOpaqueOrdering)
            return Declined("its ordering is not a key selector written at the call");

        FilterSkeletonModel? filter = null;
        var holes = ImmutableArray<(string Type, string Binding, FilterRepeat? Each)>.Empty;

        if (facts.HasFilter)
        {
            if (facts.HasOpaquePredicate)
                return Declined("its filter is not a predicate written at the call");

            var skeleton = FilterSkeleton.From(facts.Predicates, model, token,
                value => Value(value, method, model, token));

            if (skeleton is null)
                return Declined("its predicate is outside the shape the compiler prints");

            filter = skeleton;
            holes = [.. skeleton.Holes.Select(hole => (hole.Type, hole.Binding!, hole.Each))];
        }

        var parameters = new List<string>();
        var arguments = ImmutableArray.CreateBuilder<(string, string)>();

        foreach (var parameter in method.Parameters)
        {
            if (parameter.RefKind != RefKind.None || parameter.IsParams)
                return Declined("a ref, out or params parameter cannot be forwarded");

            if (Default(parameter) is not { } rendered)
                return Declined("a parameter's default could not be reproduced");

            parameters.Add(rendered);
            arguments.Add((parameter.Type.ToDisplayString(_signature), parameter.Name));
        }

        var variants = ImmutableArray.CreateBuilder<Variant>();

        foreach (var kind in _kinds)
            variants.Add(Compile(QueryChainReader.Terminated(facts, kind), filter, holes, method, model, token));

        var acceptor = Acceptors.Find(method, model.Compilation, token, out string? unsent, out var unsentAt);

        return new Source(
            key,
            method.Name,
            where,
            null,
            null,
            unsent,
            unsentAt ?? where,
            method.ContainingType.ToDisplayString(_signature),
            method.ContainingNamespace.IsGlobalNamespace ? "" : method.ContainingNamespace.ToDisplayString(),
            [.. Acceptors.Containers(method.ContainingType)],
            acceptor?.Name ?? "",
            acceptor?.IsStatic ?? false,
            method.IsStatic,
            returned.TypeArguments[0].ToDisplayString(_signature),
            string.Join(", ", parameters),
            arguments.ToImmutable(),
            Usings(declaration, method),
            variants.ToImmutable());
    }

    /// <summary>The request a chain posts once a caller's terminal is applied, or why it cannot be written.</summary>
    private static Variant Compile(
        ChainFacts facts,
        FilterSkeletonModel? filter,
        ImmutableArray<(string Type, string Binding, FilterRepeat? Each)> holes,
        IMethodSymbol method,
        SemanticModel model,
        CancellationToken token)
    {
        Variant Declined(string reason, Location? at = null)
            => new(facts.Result, reason, at, "", Reader.Root, ReplyShape.List, "", [], [], null, "", "", null);

        Variant Refused(Refusal? refusal, string otherwise)
            => Declined(refusal?.Reason ?? otherwise, refusal?.Where);

        // Rows are always read as the queried type. A projection runs over them afterwards, as
        // the runtime ran it — never by reading the reply into the projected type, which would
        // make a renamed or nested member read as null instead of failing.
        var shaped = facts.ElementType;
        Shaping? shaping = null;

        // A count answers from the connection and an existence check from the row count, so
        // neither has rows to shape.
        bool shapes = facts.Projection is not null && !facts.IsCount && facts.Result != ResultKind.Any;

        if (shapes)
        {
            if (Shaper(facts.Projection!, method, model, token, out var refused) is not { } written)
            {
                return Refused(refused,
                    "its Select reads something the replacement cannot — a member private to the "
                    + "declaring type, or the row itself where the queried type is wanted");
            }

            shaping = written;
            shaped = written.Type;
        }

        // `Take(n)` then `FirstAsync()` asks for a page twice, and which size wins is the
        // runtime's rule to make rather than this one's to guess.
        if (facts.ExplicitTake && facts.Result is not (ResultKind.Sequence or ResultKind.Page))
            return Declined("a Take in the chain and a " + facts.Result + " terminal both ask for a page");

        if (facts.Result == ResultKind.Page && facts.Paging != Paging.Cursor)
            return Declined("ToPageAsync reads a cursor page — set o => o.Paging = PagingKind.Cursor");

        string result = Reduction(facts, shaped, out var reader, out var shape);

        // The reply's own shape, which is the selection set seen from the other side. A chain
        // that projects needs the payload mirrored, because the projection is written against
        // those fields; one that does not is asking for the queried type, so the rows are built
        // as they are read and there is no mirror to copy out of.
        ResponseStructWriter.Model? reply = null;

        if (!facts.IsCount)
        {
            // Two failures wearing one message until now, and they are not the same fault: a
            // selection set that could not be derived is about the projection, and a reply that
            // could not be modelled is about the types the fields it named are declared as.
            var selection = SelectionSetWriter.Build(
                facts.ElementType, facts.Projection, model, token, out var untraceable);

            if (selection is null)
                return Refused(untraceable, "its Select could not be traced to the fields it asks for");

            reply = ResponseStructWriter.Describe(
                method.Name, facts.ElementType, selection, direct: shaping is null, out var unreadable);

            if (reply is null)
            {
                return Refused(unreadable,
                    "its reply could not be modelled — a field the element does not have, or a type "
                    + "with no certain read");
            }
        }

        var bindings = new List<DocumentBinding>();

        // The writer declines this too, but its reason is the one an author needs: a cursor-paged
        // field takes first/after, and there is no offset to put a Skip into (FGQL008 in the design).
        if (facts.HasSkip && facts.Paging == Paging.Cursor)
            return Declined("Skip is not available under cursor paging, which has no offset — use PagingKind.Offset");

        if (QueryDocumentWriter.TryWrite(facts, model, token, bindings, filter) is not { } document)
            return Declined("its document could not be printed at compile time");

        var payload = ImmutableArray.CreateBuilder<PayloadPart>();
        var bound = holes.ToBuilder();

        foreach (var binding in bindings)
        {
            switch (binding.Kind)
            {
                case BoundValue.Filter:
                    // Its holes were numbered first, which is also where the writer bound it.
                    payload.Add(new PayloadPart(binding.Name, [.. filter!.Steps]));
                    continue;

                case BoundValue.FilterValue:
                    // The structure went into the document, so this variable is one comparison's
                    // value and nothing around it — the hole on its own, with no shape to write.
                    payload.Add(new PayloadPart(binding.Name, OneValue(binding.Hole)));
                    continue;

                case BoundValue.Order:
                    if (Sort(facts, model, token) is not { } sort)
                        return Declined("its ordering keys are not members of the element");

                    payload.Add(new PayloadPart(binding.Name, sort));
                    continue;

                case BoundValue.After:
                    payload.Add(new PayloadPart(binding.Name, OneValue(bound.Count)));
                    bound.Add(("string", facts.AfterCursor!, null));
                    continue;

                case BoundValue.Before:
                    payload.Add(new PayloadPart(binding.Name, OneValue(bound.Count)));
                    bound.Add(("string", facts.BeforeCursor!, null));
                    continue;

                case BoundValue.TakeForward:
                case BoundValue.TakeBackward:
                {
                    // Both are sent; the one for the other direction is null, which the server
                    // reads as not given. Backward is "a [StartCursor] was passed".
                    if (facts.TakeValue is null
                        || Value(facts.TakeValue, method, model, token) is not { } pageSize)
                        return Declined("its page size is not a parameter or a constant");

                    string backward = "(" + facts.BeforeCursor + " is not null)";
                    string sized = "(int?)(" + pageSize + ")";

                    payload.Add(new PayloadPart(binding.Name, OneValue(bound.Count)));
                    bound.Add(("int?", binding.Kind == BoundValue.TakeForward
                        ? "(" + backward + " ? null : " + sized + ")"
                        : "(" + backward + " ? " + sized + " : null)", null));
                    continue;
                }

                case BoundValue.Take:
                case BoundValue.Skip:
                {
                    // A page the document could not write out itself, which leaves one thing it
                    // can be: a value the method was handed. Anything the compiler knew — a
                    // terminal's own page, a literal, a const — went into the document as a
                    // number and bound nothing here.
                    var argument = binding.Kind == BoundValue.Take ? facts.TakeValue : facts.SkipValue;

                    if (argument is null
                        || Value(argument, method, model, token) is not { } size)
                        return Declined("its page size is not a parameter or a constant");

                    payload.Add(new PayloadPart(binding.Name, OneValue(bound.Count)));
                    bound.Add(("int", size, null));
                    continue;
                }

                default:
                    return Declined("its document binds something this cannot write");
            }
        }

        return new Variant(facts.Result, null, null, result, reader, shape, document, payload.ToImmutable(),
            bound.ToImmutable(), shaping?.Body, shaping?.Parameter ?? "", Allocation(shaped, "source.Length"),
            reply);
    }

    /// <summary>A terminal applied straight to a call of an attributed method, or null when this is not one.</summary>
    /// <remarks>
    /// A terminal given a predicate is not one: its lambda reads values the method does not take,
    /// and <c>FGQL018</c> says so. Neither is a call whose sites cannot be intercepted.
    /// </remarks>
    private static Pair? Call(GeneratorSyntaxContext context, CancellationToken token)
    {
        var terminal = (InvocationExpressionSyntax)context.Node;
        var source = (InvocationExpressionSyntax)((MemberAccessExpressionSyntax)terminal.Expression).Expression;
        var model = context.SemanticModel;

        if (model.GetSymbolInfo(terminal, token).Symbol is not IMethodSymbol reducer
            || QueryChainReader.Outermost(reducer.ContainingType)?.ToDisplayString() != AsyncExtensions
            || !_terminals.TryGetValue(reducer.Name, out var kind)
            || terminal.ArgumentList.Arguments.Any(argument => argument.Expression is LambdaExpressionSyntax))
            return null;

        if (model.GetSymbolInfo(source, token).Symbol is not IMethodSymbol method)
            return null;

        // Only a query written as a chain is intercepted. One written as a document is a partial
        // method whose body the other generator writes.
        var attribute = method.GetAttributes().FirstOrDefault(
            x => x.AttributeClass?.ToDisplayString() == Attribute);

        if (attribute is null || Document(attribute) is not null)
            return null;

        var parameters = new List<string>();
        string? cancellation = null;

        foreach (var parameter in reducer.Parameters)
        {
            if (Default(parameter) is not { } rendered)
                return null;

            parameters.Add(rendered);

            if (cancellation is null && Is(parameter.Type, Token))
                cancellation = parameter.Name;
        }

        if (model.GetInterceptableLocation(source, token) is not { } sourceSite
            || model.GetInterceptableLocation(terminal, token) is not { } terminalSite)
            return null;

        return new Pair(
            method.OriginalDefinition.ToDisplayString(_key),
            reducer.Name,
            kind,
            sourceSite.GetInterceptsLocationAttributeSyntax(),
            terminalSite.GetInterceptsLocationAttributeSyntax(),
            reducer.ReturnType.ToDisplayString(_signature),
            string.Join(", ", parameters),
            cancellation);
    }

    /// <summary>
    /// What reading a reply leaves behind for a terminal, and the expression that turns it into
    /// what the terminal promised.
    /// </summary>
    /// <remarks>
    /// The terminal decides three things at once: what the server is asked for, what the reply
    /// looks like, and what the call returns. The reductions mirror <c>ResultMaterializer.Reduce</c>,
    /// exception messages included, so a query means what LINQ says it means.
    /// </remarks>
    private static string Reduction(ChainFacts facts, ITypeSymbol shaped, out Reader reader, out ReplyShape shape)
    {
        // A count asks the connection rather than the rows, so none are read.
        reader = facts.IsCount ? Reader.Count
            : facts.Result == ResultKind.Page ? Reader.CursorPage
            : facts.Paging == Paging.None ? Reader.Root
            : Reader.Page;

        // The same decision, in the terms the reply's reader is written in: what the rows arrive
        // wrapped in is what the document asked for them to be wrapped in.
        shape = facts.IsCount
            ? ReplyShape.Count
            : facts.Result == ResultKind.Page
            ? ReplyShape.CursorPage
            : facts.Paging switch
            {
                Paging.Cursor => ReplyShape.Cursor,
                Paging.Offset => ReplyShape.Offset,
                _ => ReplyShape.List
            };

        const string none = "\"The query returned no elements.\"";
        const string several = "\"The query returned more than one element.\"";

        return facts.Result switch
        {
            ResultKind.Count => "(int)total",
            ResultKind.LongCount => "total",
            ResultKind.Any => "rows.Length > 0",
            ResultKind.Sequence => "rows",

            // A page carries the rows as they were shaped, and where they sit in the connection.
            ResultKind.Page => "new global::Feather.GraphQL.GraphQLPage<" + shaped.ToDisplayString(_signature)
                + ">(rows, reply.StartCursor, reply.EndCursor, reply.HasNextPage, reply.HasPreviousPage)",

            ResultKind.First => "rows.Length > 0 ? rows[0] "
                + ": throw new global::System.InvalidOperationException(" + none + ")",
            ResultKind.FirstOrDefault => "rows.Length > 0 ? rows[0] : default!",
            ResultKind.Last => "rows.Length > 0 ? rows[rows.Length - 1] "
                + ": throw new global::System.InvalidOperationException(" + none + ")",
            ResultKind.LastOrDefault => "rows.Length > 0 ? rows[rows.Length - 1] : default!",
            ResultKind.Single => "rows.Length == 1 ? rows[0] "
                + ": throw new global::System.InvalidOperationException("
                + "rows.Length == 0 ? " + none + " : " + several + ")",
            _ => "rows.Length == 0 ? default! : rows.Length == 1 ? rows[0] "
                + ": throw new global::System.InvalidOperationException(" + several + ")"
        };
    }

    /// <summary>
    /// The single expression a method's body is, or null when the body is anything else.
    /// </summary>
    /// <remarks>
    /// Both spellings of the same method: an expression body, and a block whose one statement
    /// returns. Anything longer is a method that does something besides describe a query, and the
    /// something would be lost.
    /// </remarks>
    private static ExpressionSyntax? Chain(MethodDeclarationSyntax declaration)
    {
        if (declaration.ExpressionBody is { } arrow)
            return arrow.Expression;

        return declaration.Body?.Statements.Count == 1
            && declaration.Body.Statements[0] is ReturnStatementSyntax { Expression: { } returned }
            ? returned
            : null;
    }

    /// <summary>
    /// The document an attribute carried, when it carried one.
    /// </summary>
    /// <remarks>
    /// What tells the two kinds of query apart. A method with a document is implemented from it; a
    /// method without one is implemented from its own body, and it is that second kind this
    /// generator replaces the calls to.
    /// </remarks>
    private static string? Document(AttributeData attribute)
        => attribute.ConstructorArguments.Length == 1
            && attribute.ConstructorArguments[0].Value is string document
            && document.Length > 0
                ? document
                : null;

    /// <summary>
    /// The imports a copied projection needs to mean what it meant where it was written.
    /// </summary>
    /// <remarks>
    /// Its own file's usings, plus the namespace the method is declared in — which is in scope
    /// at the original site by being its own, and has to be asked for here. Types are written out
    /// in full regardless; this is for everything a using is still load-bearing for, extension
    /// methods above all.
    /// </remarks>
    private static string Usings(MethodDeclarationSyntax declaration, IMethodSymbol method)
    {
        var imports = new List<string>();

        if (declaration.SyntaxTree.GetRoot() is CompilationUnitSyntax unit)
        {
            foreach (var import in unit.Usings)
                imports.Add(import.ToString().Trim());

            // A file-scoped or block namespace can carry usings of its own.
            foreach (var declared in unit.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>())
            {
                foreach (var import in declared.Usings)
                    imports.Add(import.ToString().Trim());
            }
        }

        if (!method.ContainingNamespace.IsGlobalNamespace)
            imports.Add("using " + method.ContainingNamespace.ToDisplayString() + ";");

        return string.Join("\n", imports.Distinct().OrderBy(x => x, StringComparer.Ordinal));
    }

    /// <summary>What a projection produces, and the code that produces it.</summary>
    private readonly record struct Shaping(ITypeSymbol Type, string Parameter, string Body);

    /// <summary>
    /// Re-emits a projection so the compiled call can shape rows exactly as the chain would.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The rows are read as the <em>queried</em> type and the projection is then run over them —
    /// the same order <c>ResultMaterializer</c> does it in, and for the same reason. Reading
    /// straight into the projected type would mean matching JSON field names to members, so
    /// <c>new Row { Title = c.Name }</c> would read as null and <c>c.Continent.Name</c> would
    /// read as nothing at all: a wrong answer rather than a missing one, arrived at silently.
    /// </para>
    /// <para>
    /// What makes this possible without an expression tree is that the projection is already C#.
    /// It is not interpreted or rebuilt — it is the author's own lambda body, copied into the
    /// generated file with its type names written out in full, and compiled by their compiler as
    /// part of their assembly. So a rename shapes, a nested path shapes, and an expression
    /// shapes, because none of those are cases here: there is one case, and it is the source.
    /// </para>
    /// <para>
    /// What is declined is what the copy would not survive: a captured local, or a member the
    /// generated file cannot reach. Both are read from the symbols the body references rather
    /// than guessed at from its shape.
    /// </para>
    /// </remarks>
    private static Shaping? Shaper(
        LambdaExpressionSyntax projection,
        IMethodSymbol method,
        SemanticModel model,
        CancellationToken token,
        out Refusal? refusal)
    {
        refusal = null;

        if (projection.Body is not ExpressionSyntax body
            || model.GetSymbolInfo(projection, token).Symbol is not IMethodSymbol { Parameters.Length: 1 } lambda
            || model.GetTypeInfo(body, token).Type is not { } produced
            || produced.TypeKind == TypeKind.Error)
            return null;

        // An anonymous type is a name only its own file has. The rows are built in a file of the
        // generator's, where there is nothing to call it — which is worth saying, because the
        // projection is otherwise perfectly ordinary.
        if (produced.IsAnonymousType)
        {
            refusal = new Refusal(
                "its Select projects into an anonymous type, which cannot be named in the file the "
                + "compiled call is written to — project into a record or a class instead",
                body.GetLocation());

            return null;
        }

        var refusals = new Refusals();

        if (!Copies(body, method, model, token, row: lambda.Parameters[0], refusals))
        {
            refusal = refusals.First;
            return null;
        }

        if (Written(body, model, token, refusals) is not { } written)
        {
            refusal = refusals.First;
            return null;
        }

        return new Shaping(produced, lambda.Parameters[0].Name, written);
    }

    /// <summary>
    /// Whether an expression can be copied into the replacement and mean there what it means here.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What is declined is what the copy would not survive: a captured local, or a member the
    /// generated file cannot reach. Both are read from the symbols the expression references
    /// rather than guessed at from its shape.
    /// </para>
    /// <para>
    /// <paramref name="row"/> is the projection's parameter, when there is one. What a projection
    /// runs over is the payload's own row rather than the queried type: a struct carrying the
    /// fields the document asked for, under the names the element gives them. So a path through
    /// the parameter reads the same thing there as here — and the parameter itself does not,
    /// because it is not that type.
    /// </para>
    /// </remarks>
    private static bool Copies(
        ExpressionSyntax body,
        IMethodSymbol method,
        SemanticModel model,
        CancellationToken token,
        IParameterSymbol? row,
        Refusals refusals)
    {
        // Everything the body may name: the projection's own parameter, any a nested lambda
        // introduces, and the parameters of the method being compiled — which the replacement has
        // in scope because they are its own.
        var available = new HashSet<ISymbol>(SymbolEqualityComparer.Default);

        if (row is not null)
            available.Add(row);

        foreach (var parameter in method.Parameters)
            available.Add(parameter);

        foreach (var node in body.DescendantNodes())
        {
            if (node is ParameterSyntax declared && model.GetDeclaredSymbol(declared, token) is { } nested)
                available.Add(nested);
        }

        foreach (var node in body.DescendantNodesAndSelf())
        {
            if (model.GetSymbolInfo(node, token).Symbol is not { } symbol)
                continue;

            if (row is not null
                && node is IdentifierNameSyntax mention
                && SymbolEqualityComparer.Default.Equals(symbol, row)
                && !ReadsAField(mention, model, token))
            {
                return refusals.No(mention,
                    $"'{row.Name}' is used here as a '{row.Type.Name}' rather than read through — the rows "
                    + "the projection runs over carry the fields the query asked for and are not that "
                    + "type, so only a field of it can be named here");
            }

            switch (symbol)
            {
                // A lambda written inside the expression is part of it and is copied with it. Its
                // symbol is a method of nobody's, which no accessibility question has an answer
                // for, so it is settled here rather than by the check below saying no to it.
                case IMethodSymbol { MethodKind: MethodKind.AnonymousFunction }:
                    continue;

                // A value from the enclosing scope, which the call site does not have.
                case ILocalSymbol:
                case IRangeVariableSymbol:
                    return refusals.No(node,
                        $"'{symbol.Name}' is a local of this method, and the compiled call is written "
                        + "somewhere that cannot see it — take its value as a parameter instead");

                case IParameterSymbol parameter when !available.Contains(parameter):
                    return refusals.No(node,
                        $"'{parameter.Name}' comes from outside the method, and the compiled call has only "
                        + "the method's own parameters in scope");

                // A private helper is not reachable from the file the replacement lives in.
                case IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol
                    when !model.Compilation.IsSymbolAccessibleWithin(symbol, model.Compilation.Assembly):
                    return refusals.No(node,
                        $"'{symbol.Name}' is {Reach(symbol.DeclaredAccessibility)} to "
                        + $"'{symbol.ContainingType?.Name}', and the compiled call is written in a file of "
                        + "its own — it can name only what is reachable from anywhere in this assembly");
            }
        }

        return true;
    }

    /// <summary>How far a member reaches, as a message says it.</summary>
    private static string Reach(Accessibility accessibility)
        => accessibility switch
        {
            Accessibility.ProtectedAndInternal => "private protected",
            Accessibility.ProtectedOrInternal => "protected internal",
            Accessibility.NotApplicable => "not visible",
            _ => accessibility.ToString().ToLowerInvariant()
        };

    /// <summary>The expression as the generated file spells it, or null when it cannot be.</summary>
    private static string? Written(
        ExpressionSyntax body,
        SemanticModel model,
        CancellationToken token,
        Refusals refusals)
    {
        var qualifier = new Qualifier(refusals, model, token);
        var written = qualifier.Visit(body);

        if (!qualifier.Declined && written is not null)
            return written.ToFullString().Trim();

        refusals.Note(body, "it holds a name that cannot be written out where the compiled call lands");

        return null;
    }

    /// <summary>
    /// How an array of the shaped type is allocated.
    /// </summary>
    /// <remarks>
    /// C# spells an array's outer rank first, so an array of <c>string[]</c> is written
    /// <c>new string[n][]</c>: the size goes in the brackets the type's own spelling starts with
    /// rather than after them. Written from the symbol because the spelling cannot be reached by
    /// appending to a display string — a projection that ends in <c>ToArray()</c> is exactly the
    /// case where it would not compile.
    /// </remarks>
    private static string Allocation(ITypeSymbol shaped, string size)
    {
        var ranks = new StringBuilder();
        var element = shaped;

        while (element is IArrayTypeSymbol array)
        {
            ranks.Append('[').Append(',', array.Rank - 1).Append(']');
            element = array.ElementType;
        }

        return element.ToDisplayString(_signature) + "[" + size + "]" + ranks;
    }

    /// <summary>
    /// Whether one mention of the projection's parameter only reads a field off it.
    /// </summary>
    /// <remarks>
    /// A property is a member the row mirrors and so means the same thing on either type.
    /// Anything else — a method called on it, the parameter passed as an argument, the parameter
    /// returned as it is — wants the element itself, which the row is not.
    /// </remarks>
    private static bool ReadsAField(ExpressionSyntax mention, SemanticModel model, CancellationToken token)
    {
        var current = mention;

        while (current.Parent is ParenthesizedExpressionSyntax
               or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
            current = (ExpressionSyntax)current.Parent;

        return current.Parent is MemberAccessExpressionSyntax access
            && access.Expression == current
            && model.GetSymbolInfo(access, token).Symbol is IPropertySymbol;
    }

    /// <summary>
    /// Rewrites a copied expression's names into ones that mean the same thing anywhere.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The generated file is not the file the projection was written in. Its usings are carried
    /// over, but a type nested in the declaring class cannot be imported by any of them — so
    /// every name that binds to a type is written out in full, which needs no import to resolve
    /// and cannot be captured by one either.
    /// </para>
    /// <para>
    /// A member named on its own is the same problem wearing a different hat. <c>Sum(rows)</c>
    /// resolves where it was written because the declaring type is around it, and resolves
    /// nowhere in a file that is somewhere else — so it is written with the type that declares
    /// it. One that is not static cannot be written at all: the replacement is a static method
    /// with no instance to read it off, which is a decline rather than a guess.
    /// </para>
    /// </remarks>
    private sealed class Qualifier(
        Refusals refusals,
        SemanticModel model,
        CancellationToken token) : CSharpSyntaxRewriter
    {
        /// <summary>
        /// Set when a name binds to something that cannot be written out.
        /// </summary>
        /// <remarks>
        /// Set beside a note of what the name was and why it could not be written, so that the
        /// decline this ends in can point at it rather than at the method.
        /// </remarks>
        public bool Declined { get; private set; }

        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
            => Qualify(node) ?? base.VisitIdentifierName(node);

        public override SyntaxNode? VisitGenericName(GenericNameSyntax node)
            => Qualify(node) ?? base.VisitGenericName(node);

        private SyntaxNode? Qualify(SimpleNameSyntax node)
        {
            // The right-hand side of a member access is reached through its left, which is
            // qualified instead.
            if (node.Parent is MemberAccessExpressionSyntax access && access.Name == node)
                return null;

            // A member named in an initializer is named on the object being built, which is
            // already written out; it is not a reference to anything the generated file resolves.
            if (node.Parent is AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } assignment
                && assignment.Left == node)
                return null;

            var symbol = model.GetSymbolInfo(node, token).Symbol;

            if (symbol is ITypeSymbol type)
            {
                if (type.TypeKind == TypeKind.Error || type.IsAnonymousType)
                {
                    refusals.Note(node,
                        $"'{node}' is a type with no name the compiled call could write out — an "
                        + "anonymous type, or one that does not compile");

                    Declined = true;
                    return node;
                }

                return SyntaxFactory.ParseTypeName(type.ToDisplayString(_signature)).WithTriviaFrom(node);
            }

            if (symbol is not (IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol)
                || symbol.ContainingType is not { } owner)
                return null;

            // An instance member reached through an implicit `this`, which the replacement is not
            // inside of.
            if (!symbol.IsStatic)
            {
                refusals.Note(node,
                    $"'{symbol.Name}' is an instance member of '{owner.Name}', reached here through the "
                    + "`this` this method has — the compiled call is a static method somewhere else, with "
                    + "no instance to read it off");

                Declined = true;
                return node;
            }

            // Visited first, so a generic method's type arguments are written out too.
            var written = node is GenericNameSyntax generic
                ? base.VisitGenericName(generic) as SimpleNameSyntax
                : node;

            if (written is null)
            {
                refusals.Note(node, $"'{node}' could not be written out with the type that declares it");
                Declined = true;
                return node;
            }

            return SyntaxFactory
                .ParseExpression(owner.ToDisplayString(_signature) + "." + written.ToString())
                .WithTriviaFrom(node);
        }
    }

    /// <summary>
    /// The sort argument an ordering means, written out whole.
    /// </summary>
    /// <remarks>
    /// An ordering binds no value at all — which member and which direction are both in the
    /// syntax — so unlike a filter this leaves no holes. Mirrors
    /// <c>FilterTranslator.TranslateOrdering</c>: one object per key, nested along the member
    /// path, with the direction as its leaf.
    /// </remarks>
    private static ImmutableArray<FilterStep>? Sort(
        ChainFacts facts, SemanticModel model, CancellationToken token)
    {
        var json = new StringBuilder("[");
        int written = 0;

        foreach (var (key, descending) in facts.Ordering)
        {
            if (model.GetSymbolInfo(key, token).Symbol is not IMethodSymbol { Parameters.Length: 1 } lambda
                || key.Body is not ExpressionSyntax body
                || Path(body, lambda.Parameters[0], model, token) is not { } path)
                return null;

            if (written++ > 0)
                json.Append(',');

            foreach (string segment in path)
            {
                json.Append("{\"");
                BodyPlan.Json(json, segment);
                json.Append("\":");
            }

            json.Append(descending ? "\"DESC\"" : "\"ASC\"");

            json.Append('}', path.Count);
        }

        json.Append(']');

        // Every key and direction was decided by the compiler, so an ordering is a constant.
        return [new FilterStep(json.ToString(), -1)];
    }

    /// <summary>The field path a member chain names, or null when it is not one.</summary>
    private static IReadOnlyList<string>? Path(
        ExpressionSyntax expression,
        IParameterSymbol parameter,
        SemanticModel model,
        CancellationToken token)
    {
        var path = new List<string>();
        var current = expression;

        while (true)
        {
            switch (current)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    current = parenthesized.Expression;
                    continue;

                case MemberAccessExpressionSyntax member:
                {
                    if (model.GetSymbolInfo(member, token).Symbol is not IPropertySymbol property
                        || GraphQLTypeFacts.IsIgnored(property))
                        return null;

                    path.Insert(0, GraphQLTypeFacts.FieldName(property));
                    current = member.Expression;
                    continue;
                }

                case IdentifierNameSyntax identifier:
                    return SymbolEqualityComparer.Default.Equals(
                            model.GetSymbolInfo(identifier, token).Symbol, parameter)
                        && path.Count > 0
                        ? path
                        : null;

                default:
                    return null;
            }
        }
    }

    /// <summary>
    /// A variable that is one value and nothing else: a page size the caller passes, or a
    /// comparison's value for a filter whose structure went into the document.
    /// </summary>
    private static ImmutableArray<FilterStep> OneValue(int hole)
        => [new FilterStep("", hole)];

    /// <summary>
    /// Reads the method's <c>[EndCursor]</c> and <c>[StartCursor]</c> parameters into the chain,
    /// returning why they cannot be used, or null when they can (or there are none).
    /// </summary>
    /// <remarks>
    /// A cursor is the caller's to pass, so it can only be a parameter — and only a string one, on a
    /// cursor-paged query, at most one of each.
    /// </remarks>
    private static string? Cursors(IMethodSymbol method, ChainFacts facts)
    {
        foreach (var parameter in method.Parameters)
        {
            bool end = HasAttribute(parameter, EndCursor);
            bool start = HasAttribute(parameter, StartCursor);

            if (!end && !start)
                continue;

            if (end && start)
                return "'" + parameter.Name + "' is marked as both the [StartCursor] and the [EndCursor]";

            if (parameter.Type.SpecialType != SpecialType.System_String)
                return "its cursor parameter '" + parameter.Name + "' is not a string";

            if (facts.Paging != Paging.Cursor)
                return "[StartCursor] and [EndCursor] need cursor paging — set o => o.Paging = PagingKind.Cursor";

            if (end)
            {
                if (facts.AfterCursor is not null)
                    return "more than one parameter is marked [EndCursor]";

                facts.AfterCursor = parameter.Name;
            }
            else
            {
                if (facts.BeforeCursor is not null)
                    return "more than one parameter is marked [StartCursor]";

                facts.BeforeCursor = parameter.Name;
            }
        }

        return null;

        static bool HasAttribute(IParameterSymbol parameter, string name)
            => parameter.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == name);
    }

    /// <summary>
    /// The code a comparison's value is read from at the call, or null when there is none.
    /// </summary>
    /// <remarks>
    /// Only two things qualify, and for the same reason: they mean the same where the call is as
    /// they did where the chain was written. A parameter is handed over by the caller, and a
    /// constant is itself — re-rendered as a literal rather than by its name, since the name it
    /// was written under may not be in scope in the generated file.
    /// </remarks>
    private static string? Value(
        ExpressionSyntax expression,
        IMethodSymbol method,
        SemanticModel model,
        CancellationToken token)
    {
        if (expression is IdentifierNameSyntax identifier
            && Bound(identifier, method, model, token) is { } parameter)
            return parameter;

        return model.GetConstantValue(expression, token) is { HasValue: true, Value: var value }
            ? Constant(value)
            : null;
    }

    /// <summary>The parameter an identifier names, or null when it names something else.</summary>
    private static string? Bound(
        IdentifierNameSyntax identifier,
        IMethodSymbol method,
        SemanticModel model,
        CancellationToken token)
        => model.GetSymbolInfo(identifier, token).Symbol is IParameterSymbol parameter
            && method.Parameters.Any(p => SymbolEqualityComparer.Default.Equals(p, parameter))
            ? parameter.Name
            : null;

    /// <summary>A constant written back out as a literal, or null when it is not one this writes.</summary>
    private static string? Constant(object? value)
        => value switch
        {
            null => "null",
            string text => SyntaxFactory.Literal(text).ToFullString(),
            bool flag => flag ? "true" : "false",
            int number => SyntaxFactory.Literal(number).ToFullString(),
            long number => SyntaxFactory.Literal(number).ToFullString(),
            double number => SyntaxFactory.Literal(number).ToFullString(),
            decimal number => SyntaxFactory.Literal(number).ToFullString(),
            _ => null
        };

    /// <summary>A parameter as the interceptor has to declare it, default included.</summary>
    /// <remarks>
    /// An interceptor stands in for what it replaces, so a default that is not reproduced is a
    /// compile error at every call that relied on it.
    /// </remarks>
    private static string? Default(IParameterSymbol parameter)
    {
        string rendered = parameter.Type.ToDisplayString(_signature) + " " + parameter.Name;

        if (!parameter.HasExplicitDefaultValue)
            return rendered;

        if (parameter.ExplicitDefaultValue is null)
            return rendered + (parameter.Type.IsReferenceType ? " = null" : " = default");

        return Constant(parameter.ExplicitDefaultValue) is { } constant
            ? rendered + " = " + constant
            : null;
    }

    private static bool Is(ITypeSymbol? type, string qualified)
        => type?.ToDisplayString(_qualified) == qualified;

    /// <summary>
    /// How a method is named when the name has to tell it from every other method.
    /// </summary>
    /// <remarks>
    /// The containing type and the parameters, because neither is optional for this job: a
    /// fully-qualified display of a method leaves both out by default, so two methods called
    /// <c>ByCodeAsync</c> in two services would be one key — and every call to either would be
    /// intercepted by both, which the compiler reports as a call intercepted twice.
    /// </remarks>
    private static readonly SymbolDisplayFormat _key = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMemberOptions(SymbolDisplayMemberOptions.IncludeContainingType
            | SymbolDisplayMemberOptions.IncludeParameters)
        .WithParameterOptions(SymbolDisplayParameterOptions.IncludeType);

    private static readonly SymbolDisplayFormat _signature =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
            | SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    private static readonly SymbolDisplayFormat _qualified =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions
            & ~SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>
    /// Runs the projection over the rows, once each, in place of the sequence that was read.
    /// </summary>
    /// <remarks>
    /// A loop rather than <c>Select</c>: the length is known, so the result is allocated once and
    /// filled, with no enumerator and no intermediate. The body is the author's own — the row is
    /// bound to a local under the name their lambda gave it, and what follows is what they wrote.
    /// </remarks>
    private static void Shape(StringBuilder builder, Variant query)
    {
        if (query.Shaper is not { } projection)
            return;

        builder.Append("            var rows = new ").Append(query.ShapedRows).Append(";\n")
            .Append("\n")
            .Append("            for (int i = 0; i < source.Length; i++)\n")
            .Append("            {\n")
            .Append("                var ").Append(query.ShaperParameter).Append(" = source[i];\n")
            .Append("\n")
            .Append("                rows[i] = ").Append(projection).Append(";\n")
            .Append("            }\n\n");
    }

    private static void Emit(
        SourceProductionContext context,
        ImmutableArray<Source> sources,
        ImmutableArray<Pair> pairs)
    {
        if (sources.IsDefaultOrEmpty)
            return;

        foreach (var source in sources.Distinct())
        {
            if (source.Declined is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    GraphQLDiagnostics.NotCompiled, source.DeclinedAt ?? source.Where, source.Name, source.Declined));
            }
            else if (source.Unsent is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    GraphQLDiagnostics.NotSent, source.UnsentAt ?? source.Where, source.Name, source.Unsent));
            }
        }

        var called = pairs.Distinct()
            .GroupBy(pair => pair.Key)
            .ToDictionary(group => group.Key, group => group.ToList());

        var written = new List<Source>();

        // A file each, rather than one file for all of them. A compiled projection is the
        // author's own source, so the file it lands in has to carry the imports its own file had
        // — and two queries from two files may import names that collide.
        int index = 0;
        foreach (var source in sources.Distinct()
                     .Where(x => x.Declined is null && x.Unsent is null && called.ContainsKey(x.Key))
                     .OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            // A terminal the chain cannot be compiled for is reported where it was asked for, and
            // only there: the same chain may be perfectly good under every other terminal.
            var usable = new List<Pair>();

            foreach (var pair in called[source.Key])
            {
                var variant = source.Variants.First(v => v.Kind == pair.Kind);

                if (variant.Declined is null)
                {
                    usable.Add(pair);
                    continue;
                }

                context.ReportDiagnostic(Diagnostic.Create(
                    GraphQLDiagnostics.NotCompiled,
                    variant.DeclinedAt ?? source.Where,
                    source.Name,
                    "with " + pair.Terminal + ", " + variant.Declined));
            }

            if (usable.Count == 0)
                continue;

            context.AddSource(
                "GraphQLCompiledQuery" + index + ".g.cs",
                SourceText.From(File(source, usable, index), Encoding.UTF8));

            written.Add(source);
            index++;
        }

        // One sender per type, however many of its queries were compiled.
        foreach (var owner in written.GroupBy(source => source.Owner))
        {
            var first = owner.First();

            context.AddSource(
                "GraphQLAcceptor." + Hint(first) + ".g.cs",
                SourceText.From(Stub(first), Encoding.UTF8));
        }
    }

    /// <summary>A file name that says which type it belongs to, with what a file name cannot carry folded away.</summary>
    private static string Hint(Source source)
    {
        var builder = new StringBuilder();

        foreach (char c in source.Owner.Replace("global::", ""))
            builder.Append(char.IsLetterOrDigit(c) || c == '.' ? c : '_');

        return builder.ToString();
    }

    /// <summary>
    /// The method a type's compiled queries are sent through, added to the type itself.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Inside the type because the acceptor is usually private, and the interceptors are
    /// somewhere else: a part of the type can read what the type holds, and nothing else can.
    /// </para>
    /// <para>
    /// What it calls is the acceptor's <c>SendGraphQLAsync</c>, bound the way any extension method
    /// is: the provider that declares one for the acceptor's type is what sends the request. This
    /// file imports the namespace providers declare it in, and names nothing else.
    /// </para>
    /// </remarks>
    private static string Stub(Source source)
    {
        var builder = new StringBuilder("// <auto-generated/>\n#nullable enable\n\n")
            .Append("using global::").Append(Acceptors.Namespace).Append(";\n\n");

        string indent = "";

        if (source.Namespace.Length > 0)
        {
            builder.Append("namespace ").Append(source.Namespace).Append("\n{\n");
            indent = "    ";
        }

        foreach (string container in source.Containers)
        {
            builder.Append(indent).Append(container).Append('\n').Append(indent).Append("{\n");
            indent += "    ";
        }

        builder
            .Append(indent).Append("/// <summary>Hands a compiled query's request to this type's acceptor.</summary>\n")
            .Append(indent).Append("[global::System.ComponentModel.EditorBrowsable(")
            .Append("global::System.ComponentModel.EditorBrowsableState.Never)]\n")
            .Append(indent).Append("internal ").Append(source.AcceptorIsStatic ? "static " : "")
            .Append("global::System.Threading.Tasks.ValueTask<TResult> ").Append(Sender).Append("<TResult>(\n")
            .Append(indent).Append("    global::System.ReadOnlyMemory<byte> body,\n")
            .Append(indent).Append("    global::Feather.GraphQL.Serialization.GraphQLReplyParser<TResult> parse,\n")
            .Append(indent).Append("    global::System.Threading.CancellationToken cancellationToken)\n")
            .Append(indent).Append("    => ").Append(source.Acceptor).Append('.').Append(Acceptors.Send)
            .Append("(body, parse, cancellationToken);\n");

        foreach (var _ in source.Containers)
        {
            indent = indent.Substring(4);
            builder.Append(indent).Append("}\n");
        }

        if (source.Namespace.Length > 0)
            builder.Append("}\n");

        return builder.ToString();
    }

    /// <summary>
    /// One compiled query's file: the replacement for each call, the replacement for each
    /// terminal, and the reader each terminal reads its reply with.
    /// </summary>
    private static string File(Source source, List<Pair> pairs, int index)
    {
        var builder = new StringBuilder("// <auto-generated/>\n#nullable enable\n\n");

        if (source.Usings.Length > 0)
            builder.Append(source.Usings).Append("\n\n");

        builder.Append("""
            namespace System.Runtime.CompilerServices
            {
                /// <summary>Declared here because the framework does not ship it.</summary>
                [global::System.AttributeUsage(global::System.AttributeTargets.Method, AllowMultiple = true)]
                file sealed class InterceptsLocationAttribute : global::System.Attribute
                {
                    public InterceptsLocationAttribute(int version, string data)
                    {
                        _ = version;
                        _ = data;
                    }
                }
            }

            namespace Feather.GraphQL.Linq.Generated
            {
                /// <summary>
                /// One compiled query: every call to the method whose chain it was written from,
                /// and every terminal applied to one. The chain itself never runs.
                /// </summary>
                file static class CompiledQueries
                {

            """);

        string call = source.Name + "_Call";

        Called(builder, source, call, pairs.Select(p => p.SourceSite).Distinct().ToList(), index);

        var terminals = pairs.GroupBy(pair => pair.Terminal).OrderBy(group => group.Key, StringComparer.Ordinal);

        foreach (var terminal in terminals)
        {
            var variant = source.Variants.First(v => v.Kind == terminal.First().Kind);

            Terminal(builder, source, variant, call, terminal.First(), [.. terminal.Select(p => p.TerminalSite)], index);
        }

        builder.Append("    }\n\n");

        Holder(builder, source, call);

        foreach (var variant in terminals.Select(group => source.Variants.First(v => v.Kind == group.First().Kind)).Distinct())
        {
            string prefix = Prefix(source, variant);

            var reply = variant.Reply is { } described
                ? ResponseStructWriter.Rename(described, source.Name, prefix)
                : null;

            ResponseStructWriter.Write(builder, reply, prefix, variant.Shape);
            Parser(builder, source, variant, prefix, reply);
        }

        return builder.Append("}\n").ToString();
    }

    /// <summary>What one variant's generated types are called.</summary>
    /// <remarks>
    /// The method's own name, so generated code is findable from the code that caused it, and the
    /// terminal's kind, since two terminals over one chain read two different replies.
    /// </remarks>
    private static string Prefix(Source source, Variant variant) => source.Name + "_" + variant.Kind;

    /// <summary>
    /// The replacement for a call to the method: keep the arguments, run nothing.
    /// </summary>
    /// <remarks>
    /// The method's own body would build the expression tree this exists to avoid. What the
    /// terminal needs from the call is its arguments, and the instance it was made on — which is
    /// where the query is sent from.
    /// </remarks>
    private static void Called(StringBuilder builder, Source source, string call, List<string> sites, int index)
    {
        foreach (string site in sites)
            builder.Append("        ").Append(site).Append('\n');

        builder.Append("        public static global::System.Linq.IQueryable<").Append(source.Element)
            .Append("> Called").Append(index).Append('(');

        if (!source.IsStatic)
        {
            builder.Append("this ").Append(source.Owner).Append(" receiver")
                .Append(source.Parameters.Length > 0 ? ", " : "");
        }

        builder.Append(source.Parameters).Append(")\n")
            .Append("            => new ").Append(call).Append('(')
            .Append(string.Join(", ", (source.IsStatic ? Enumerable.Empty<string>() : ["receiver"])
                .Concat(source.Arguments.Select(a => a.Name))))
            .Append(");\n\n");
    }

    /// <summary>
    /// What a call to the method is replaced with: its arguments, held for the terminal.
    /// </summary>
    /// <remarks>
    /// A queryable only so that it can stand where the call's result stood. Nothing composes it
    /// and nothing enumerates it — the terminal is replaced too — so every member of the interface
    /// says so if it is reached some way the compiler did not see.
    /// </remarks>
    private static void Holder(StringBuilder builder, Source source, string call)
    {
        const string refusal = "throw new global::System.NotSupportedException("
            + "\"A compiled query runs only through the terminal applied to its call.\")";

        string element = source.Element;

        builder.Append("    /// <summary>A call to <c>").Append(source.Name)
            .Append("</c>, held for the terminal that runs it.</summary>\n")
            .Append("    file sealed class ").Append(call).Append(" : global::System.Linq.IQueryable<")
            .Append(element).Append(">\n")
            .Append("    {\n");

        if (!source.IsStatic)
            builder.Append("        public readonly ").Append(source.Owner).Append(" __receiver;\n");

        foreach (var (type, name) in source.Arguments)
            builder.Append("        public readonly ").Append(type).Append(" @").Append(name).Append(";\n");

        var fields = new List<(string Type, string Name)>();

        if (!source.IsStatic)
            fields.Add((source.Owner, "__receiver"));

        fields.AddRange(source.Arguments);

        builder.Append('\n')
            .Append("        public ").Append(call).Append('(')
            .Append(string.Join(", ", fields.Select(f => f.Type + " @" + f.Name))).Append(")\n")
            .Append("        {\n");

        foreach (var (_, name) in fields)
            builder.Append("            this.@").Append(name).Append(" = @").Append(name).Append(";\n");

        builder.Append("        }\n\n")
            .Append("        global::System.Type global::System.Linq.IQueryable.ElementType => typeof(")
            .Append(element).Append(");\n")
            .Append("        global::System.Linq.Expressions.Expression global::System.Linq.IQueryable.Expression => ")
            .Append(refusal).Append(";\n")
            .Append("        global::System.Linq.IQueryProvider global::System.Linq.IQueryable.Provider => ")
            .Append(refusal).Append(";\n")
            .Append("        public global::System.Collections.Generic.IEnumerator<").Append(element)
            .Append("> GetEnumerator() => ").Append(refusal).Append(";\n")
            .Append("        global::System.Collections.IEnumerator global::System.Collections.IEnumerable.GetEnumerator() => ")
            .Append(refusal).Append(";\n")
            .Append("    }\n\n");
    }

    /// <summary>
    /// The replacement for one terminal: write the request from the call's arguments, hand it to
    /// the type's acceptor, read the reply, reduce it.
    /// </summary>
    private static void Terminal(
        StringBuilder builder,
        Source source,
        Variant variant,
        string call,
        Pair pair,
        List<string> sites,
        int index)
    {
        string token = pair.CancellationToken ?? "default";
        string prefix = Prefix(source, variant);

        foreach (string site in sites)
            builder.Append("        ").Append(site).Append('\n');

        builder.Append("        public static async ").Append(pair.Returns).Append(' ')
            .Append(pair.Terminal).Append(index)
            .Append("(this global::System.Linq.IQueryable<").Append(source.Element).Append("> __source")
            .Append(pair.Parameters.Length > 0 ? ", " : "").Append(pair.Parameters).Append(")\n")
            .Append("        {\n")
            .Append("            var __call = (").Append(call).Append(")__source;\n");

        // The method's parameters, under their own names, because that is what the document's
        // values and the projection were written against.
        foreach (var (type, name) in source.Arguments)
        {
            builder.Append("            ").Append(type).Append(" @").Append(name)
                .Append(" = __call.@").Append(name).Append(";\n");
        }

        var plan = Body(variant);

        builder.Append('\n')
            .Append("            // The envelope, the document and the shape of the variables are constants the\n")
            .Append("            // compiler printed; only the values between them are written here.\n")
            .Append("            using var body = global::Feather.GraphQL.Serialization.PooledBody.Rent(")
            .Append(plan.ConstantLength).Append(");\n\n");

        plan.Emit(builder, "            ", "body");

        string sender = (source.AcceptorIsStatic ? source.Owner : "__call.__receiver") + "." + Sender;

        builder.Append('\n').Append("            ");

        // A count reads the connection's own field and never sees a row; everything else reads
        // rows, from inside the paging wrapper when there is one.
        if (variant.Read == Reader.CursorPage)
        {
            // A page keeps the reply, whose pageInfo the result is built from once the rows are shaped.
            builder.Append("var reply = await ").Append(sender).Append("(body.Written, ")
                .Append(prefix).Append("_Parser.ParsePage, ").Append(token).Append(").ConfigureAwait(false);\n")
                .Append("            var ").Append(variant.Shaper is null ? "rows" : "source").Append(" = reply.Rows;\n\n");

            Shape(builder, variant);
        }
        else if (variant.Read == Reader.Count)
        {
            // The parser says a reply with no count carried no data, which the transport reports
            // as it reports any other reply without an answer. This is for one that does not.
            builder.Append("long total = await ").Append(sender).Append("(body.Written, ")
                .Append(prefix).Append("_Parser.ParseCount, ").Append(token).Append(").ConfigureAwait(false)\n")
                .Append("                ?? throw new global::System.InvalidOperationException(")
                .Append("\"The reply carried no totalCount.\");\n\n");
        }
        else
        {
            // The generated parser reads this query's own reply: no contract to resolve, and
            // nothing materialized that is not the answer. A projection still shapes afterwards,
            // over rows that mirror the payload rather than over the queried type.
            builder.Append("var ").Append(variant.Shaper is null ? "rows" : "source").Append(" = await ")
                .Append(sender).Append("(body.Written, ").Append(prefix).Append("_Parser.Parse, ")
                .Append(token).Append(").ConfigureAwait(false);\n\n");

            Shape(builder, variant);
        }

        // The one terminal whose answer is not the reduction's own type.
        string result = pair.Terminal == "ToListAsync"
            ? "new global::System.Collections.Generic.List<" + source.Element + ">(rows)"
            : variant.Result;

        builder.Append("            return ").Append(result).Append(";\n")
            .Append("        }\n\n");
    }

    /// <summary>
    /// Writes the parser the acceptor hands one variant's reply to.
    /// </summary>
    /// <remarks>
    /// The whole of what a transport knows about a compiled read: a method taking the reply's
    /// bytes and giving back the rows, with the envelope's two answers as out parameters. What it
    /// does inside is this query's own generated reader, which nothing outside this file names.
    /// </remarks>
    private static void Parser(
        StringBuilder builder, Source source, Variant variant, string prefix, ResponseStructWriter.Model? reply)
    {
        bool count = reply is null;

        builder.Append("    /// <summary>Reads one reply to <c>").Append(source.Name).Append("</c> under ")
            .Append(variant.Kind).Append(".</summary>\n")
            .Append("    file static class ").Append(prefix).Append("_Parser\n")
            .Append("    {\n");

        if (variant.Read == Reader.CursorPage)
        {
            builder.Append("        public static ").Append(prefix).Append("_Reply ParsePage(\n")
                .Append("            global::System.ReadOnlySpan<byte> json,\n")
                .Append("            out bool hasData,\n")
                .Append("            out bool hasErrors)\n")
                .Append("        {\n")
                .Append("            var reply = ").Append(prefix).Append("_Reply.Read(json);\n\n")
                .Append("            hasData = reply.HasData;\n")
                .Append("            hasErrors = reply.HasErrors;\n\n")
                .Append("            return reply;\n")
                .Append("        }\n")
                .Append("    }\n\n");

            return;
        }

        builder.Append("        public static ").Append(count ? "long?" : reply!.Name + "[]")
            .Append(count ? " ParseCount(\n" : " Parse(\n")
            .Append("            global::System.ReadOnlySpan<byte> json,\n")
            .Append("            out bool hasData,\n")
            .Append("            out bool hasErrors)\n")
            .Append("        {\n")
            .Append("            var reply = ").Append(prefix).Append("_Reply.Read(json);\n\n");

        // A count with no totalCount in it answered nothing, however much data it carried: the
        // transport is told so, and reports it the way it reports any reply with no answer.
        builder.Append(count
                ? "            hasData = reply.HasData && reply.TotalCount is not null;\n"
                : "            hasData = reply.HasData;\n")
            .Append("            hasErrors = reply.HasErrors;\n\n")
            .Append("            return reply.").Append(count ? "TotalCount" : "Rows").Append(";\n")
            .Append("        }\n")
            .Append("    }\n\n");
    }

    /// <summary>
    /// The request body this query posts, as constants and the values between them.
    /// </summary>
    /// <remarks>
    /// The document was printed at build time and so was the shape of everything around the
    /// values — the envelope, the variable names, the filter's fields and operations, the
    /// ordering. What is left for run time is the values themselves, which are the arguments the
    /// intercepted call was given.
    /// </remarks>
    private static BodyPlan Body(Variant variant)
    {
        var plan = new BodyPlan();

        plan.Const("{");
        plan.Property("query");
        plan.Text(variant.Document);

        if (variant.Payload.IsEmpty)
        {
            plan.Const("}");

            return plan;
        }

        plan.Const(",");
        plan.Property("variables");
        plan.Const("{");

        for (int i = 0; i < variant.Payload.Length; i++)
        {
            var part = variant.Payload[i];

            plan.Separated(i);
            plan.Property(part.Name);

            foreach (var step in part.Steps)
            {
                if (step.Hole < 0)
                    plan.Const(step.Json);
                else if (variant.Holes[step.Hole].Each is { } each)
                    plan.Each(variant.Holes[step.Hole].Binding, each.Prefix, each.Suffix);
                else
                    plan.Value(variant.Holes[step.Hole].Binding);
            }
        }

        plan.Const("}}");

        return plan;
    }
}
