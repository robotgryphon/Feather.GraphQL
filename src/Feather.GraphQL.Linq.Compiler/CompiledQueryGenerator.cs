using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Feather.GraphQL.Linq.Compiler.Emission;
using Feather.GraphQL.Linq.Compiler.Folding;
using Feather.GraphQL.Linq.Compiler.Tokenizing;
using Feather.GraphQL.Linq.Compiler.Tree;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Feather.GraphQL.Linq.Compiler;

/// <summary>
/// Compiles a <c>[GraphQLQuery]</c> method's chain into the request it stands for, and replaces
/// every terminal applied to a call of it with that request.
/// </summary>
/// <remarks>
/// <para>
/// The method is the source: its body is the chain, it returns the queryable, and its parameters
/// are the only values the chain may read. The terminal is the caller's, written where the method
/// is called — <c>ByCode(code).FirstAsync(token)</c> — and the pair is what is compiled.
/// </para>
/// <para>
/// It works in three passes, each with one job:
/// </para>
/// <list type="number">
/// <item><b>Fold</b> (<see cref="ChainFolder"/>): every value the chain reads is resolved, once —
/// a constant into the literal it is, a parameter into the variable it will be.</item>
/// <item><b>Tokenize</b> (<see cref="QueryTokenizer"/>): the folded chain becomes a
/// <see cref="QueryTree"/>, the query's standard form, as plain data with no syntax in it.</item>
/// <item><b>Emit</b> (<see cref="QueryPlanner"/>, <see cref="QueryEmitter"/>): for each terminal a
/// caller applies, the tree becomes the request, the reader and the interceptors.</item>
/// </list>
/// <para>
/// The first two read C# and run where the semantic model is; the third reads only the tree. So a
/// method is described once per edit, compared by value, and written only when it changed.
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
    private const string Token = "global::System.Threading.CancellationToken";
    private const string Queryable = "global::System.Linq.IQueryable<T>";
    private const string AsyncExtensions = "Feather.GraphQL.Linq.Query.GraphQLAsyncQueryableExtensions";

    /// <summary>Where <c>ToGraphQLQuery</c> is declared, apart from the terminals that send.</summary>
    internal const string QueryStringExtensions = "Feather.GraphQL.Linq.Query.GraphQLQueryStringExtensions";

    /// <summary>The terminal that sends nothing, and answers with the document instead.</summary>
    internal const string QueryString = "ToGraphQLQuery";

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
        ["ToPageAsync"] = ResultKind.Page,

        // The document every other terminal's sequence would send, handed back rather than sent.
        [QueryString] = ResultKind.Sequence
    };

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // Passes one and two, per method. What comes out is compared by value, so an edit that
        // does not change a query does not change what is written for it.
        var sources = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                Attribute,
                static (node, _) => node is MethodDeclarationSyntax,
                static (context, token) => Describe(context, token))
            .Where(static x => x is not null)
            .WithTrackingName("Describe")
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
            .WithTrackingName("Call")
            .Collect();

        // Pass three.
        context.RegisterSourceOutput(
            sources.Combine(pairs),
            static (context, found) => Emit(context, found.Left!, found.Right!));
    }

    /// <summary>
    /// Reads one attributed method through the first two passes, down to the plain data its
    /// replacements are written from.
    /// </summary>
    private static QueryMethod? Describe(GeneratorAttributeSyntaxContext context, CancellationToken token)
    {
        if (context.TargetSymbol is not IMethodSymbol method
            || context.TargetNode is not MethodDeclarationSyntax declaration)
            return null;

        var model = context.SemanticModel;
        string key = method.OriginalDefinition.ToDisplayString(_key);
        var where = LocationInfo.From(declaration.Identifier.GetLocation());

        QueryMethod Declined(Decline decline)
            => new(key, method.Name, where, decline, null, "", "", EquatableArray<string>.Empty, "", false,
                method.IsStatic, "", "", EquatableArray<Argument>.Empty, "", null);

        if (method.IsGenericMethod || method.PartialImplementationPart is not null)
            return Declined(new Decline("a compiled query is a plain method, with the chain as its body", null));

        // The terminal is the caller's, so the method hands back what the chain built. One that
        // awaits its own terminal is the shape this surface used to have, and saying so is kinder
        // than saying only that the type is wrong.
        if (method.ReturnType is not INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } returned
            || returned.ConstructedFrom.ToDisplayString(_qualified) != Queryable)
        {
            return Declined(new Decline(
                "a chain's method returns the IQueryable<T> it builds, and its terminal is applied "
                + "where the method is called — ByCode(code).FirstAsync(token)", null));
        }

        // The body has to be one expression. A method whose body is a sequence of statements does
        // something besides describe a query, and the something would be silently skipped.
        if (Chain(declaration) is not { } body)
            return Declined(new Decline("its body is more than the chain it stands for", null));

        var unread = new Refusals();
        var layers = new List<ChainLayer>();

        if (Read(method, declaration, body, model, null, layers, token, unread, out var unreadable) is not { } facts)
            return Declined(unreadable!);

        // The operation names inside a filter are the dialect's, and the ones written here are
        // the default provider's.
        if (facts.SetsFilterProvider && facts.HasFilter)
            return Declined(new Decline("its options name a filter dialect other than the one this writes", null));

        if (facts.HasOpaqueOrdering)
            return Declined(new Decline("its ordering is not a key selector written at the call", null));

        // Pass one: every value resolved.
        if (ChainFolder.Fold(facts, new ChainLayers(layers), token, out var unfolded) is not { } folded)
            return Declined(unfolded!);

        // Pass two: the query's standard form.
        if (QueryTokenizer.Tokenize(folded, method.Name, model, token, out var untokenized) is not { } tree)
            return Declined(untokenized!);

        var parameters = new List<string>();
        var arguments = new List<Argument>();

        foreach (var parameter in method.Parameters)
        {
            if (parameter.RefKind != RefKind.None || parameter.IsParams)
                return Declined(new Decline("a ref, out or params parameter cannot be forwarded", null));

            if (Default(parameter) is not { } rendered)
                return Declined(new Decline("a parameter's default could not be reproduced", null));

            parameters.Add(rendered);
            arguments.Add(new Argument(parameter.Type.ToDisplayString(_signature), parameter.Name));
        }

        var acceptor = Acceptors.Find(method, model.Compilation, token, out string? unsent, out var unsentAt);

        return new QueryMethod(
            key,
            method.Name,
            where,
            null,
            unsent is null ? null : new Decline(unsent, LocationInfo.From(unsentAt)),
            method.ContainingType.ToDisplayString(_signature),
            method.ContainingNamespace.IsGlobalNamespace ? "" : method.ContainingNamespace.ToDisplayString(),
            EquatableArray.From(Acceptors.Containers(method.ContainingType)),
            acceptor?.Name ?? "",
            acceptor?.IsStatic ?? false,
            method.IsStatic,
            returned.TypeArguments[0].ToDisplayString(_signature),
            string.Join(", ", parameters),
            EquatableArray.From(arguments),
            string.Join("\n", layers
                .SelectMany(layer => Usings((MethodDeclarationSyntax)layer.Declaration, layer.Method).Split('\n'))
                .Where(line => line.Length > 0)
                .Distinct()
                .OrderBy(line => line, StringComparer.Ordinal)),
            tree);
    }

    /// <summary>How many query methods deep a chain may build on others before this gives up.</summary>
    private const int MaximumLayers = 8;

    /// <summary>
    /// Reads a method's chain — and, when it starts from a call to another query method, that
    /// method's chain beneath it — or says why it cannot be read.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A chain starts either at <c>GraphQLQueryable.For</c> or at a call to another
    /// <c>[GraphQLQuery]</c> method, which is a base to build on: its chain is read in its own
    /// method, against its own file, and what this method adds is applied after it. The base is
    /// never called — its body is read as the start of this one, and the compiled call is this
    /// method's.
    /// </para>
    /// <para>
    /// What the base is handed has to be something a document can say: a parameter of the method
    /// calling it, which stays a variable named after that parameter, or a constant, which is
    /// written in. Each layer is added to <paramref name="layers"/>, the compiled method first.
    /// </para>
    /// </remarks>
    private static ChainFacts? Read(
        IMethodSymbol method,
        MethodDeclarationSyntax declaration,
        ExpressionSyntax body,
        SemanticModel model,
        IReadOnlyDictionary<IParameterSymbol, Value>? handed,
        List<ChainLayer> layers,
        CancellationToken token,
        Refusals unread,
        out Decline? declined)
    {
        declined = null;
        layers.Add(new ChainLayer(method, declaration, model, handed));

        // One entry point, so there is one chain and no question which one the method is about.
        var entries = declaration.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(call => model.GetSymbolInfo(call, token).Symbol is IMethodSymbol origin
                && EntryPoints.IsEntryPoint(origin))
            .ToList();

        if (entries.Count == 1 && model.GetSymbolInfo(entries[0], token).Symbol is IMethodSymbol entryPoint)
        {
            if (QueryChainReader.ReadSource(entries[0], entryPoint, body, model, token, unread) is { } facts)
                return facts;

            declined = Decline.From(unread.First, "its chain could not be read as one query that is the whole of its body");
            return null;
        }

        if (entries.Count > 1 || Base(body, model, token) is not { } call)
        {
            declined = new Decline("its body does not hold exactly one query", null);
            return null;
        }

        var based = (IMethodSymbol)model.GetSymbolInfo(call, token).Symbol!;
        string named = "'" + based.Name + "'";

        if (layers.Count >= MaximumLayers
            || layers.Any(layer => SymbolEqualityComparer.Default.Equals(layer.Method, based.OriginalDefinition)))
        {
            declined = new Decline("it builds on " + named + ", which builds back on it", LocationInfo.From(call.GetLocation()));
            return null;
        }

        if (based.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(token) is not MethodDeclarationSyntax underneath
            || Chain(underneath) is not { } beneath
            || based.IsGenericMethod)
        {
            declined = new Decline(
                "it builds on " + named + ", whose chain is not one this compilation can read — a query "
                + "method can build only on another declared in the same project", LocationInfo.From(call.GetLocation()));
            return null;
        }

        // What the base is handed, folded where it is handed — so a parameter of this method stays
        // its variable, and one this method was itself handed is whatever that was.
        var arguments = new Dictionary<IParameterSymbol, Value>(SymbolEqualityComparer.Default);
        var here = new ChainLayers(layers);

        if (model.GetOperation(call, token) is not Microsoft.CodeAnalysis.Operations.IInvocationOperation invocation)
        {
            declined = new Decline("its call to " + named + " could not be read", LocationInfo.From(call.GetLocation()));
            return null;
        }

        foreach (var argument in invocation.Arguments)
        {
            if (argument.Parameter is not { } parameter)
                continue;

            var value = argument.ArgumentKind == Microsoft.CodeAnalysis.Operations.ArgumentKind.DefaultValue
                ? (parameter.HasExplicitDefaultValue
                    ? ChainFolder.Known(new Optional<object?>(parameter.ExplicitDefaultValue))
                    : null)
                : ChainFolder.Fold(argument.Value.Syntax as ExpressionSyntax, here, token);

            if (value is null)
            {
                declined = new Decline(
                    "it hands " + named + " a value for '" + parameter.Name + "' that is neither one of its own "
                    + "parameters nor a constant, and only those can be written into the query",
                    LocationInfo.From(argument.Syntax.GetLocation()));
                return null;
            }

            arguments[parameter.OriginalDefinition] = value;
        }

        var beneathModel = underneath.SyntaxTree == model.SyntaxTree
            ? model
            : model.Compilation.GetSemanticModel(underneath.SyntaxTree);

        if (Read(based.OriginalDefinition, underneath, beneath, beneathModel, arguments, layers, token, new Refusals(),
                out _) is not { } start)
        {
            declined = new Decline(
                "it builds on " + named + ", which cannot be compiled itself", LocationInfo.From(call.GetLocation()));
            return null;
        }

        if (QueryChainReader.ReadOver(start, call, body, model, token, unread) is { } built)
            return built;

        declined = Decline.From(unread.First, "its chain could not be read as one query that is the whole of its body");
        return null;
    }

    /// <summary>
    /// The call to another query method a chain starts from, or null when it does not start from one.
    /// </summary>
    /// <remarks>
    /// The innermost call of the chain, reached through the operators applied to it. It is named
    /// bare, or through <c>this</c>, <c>base</c> or its type: anything else would be a receiver
    /// evaluated for nothing, since the base is read rather than called.
    /// </remarks>
    private static InvocationExpressionSyntax? Base(ExpressionSyntax body, SemanticModel model, CancellationToken token)
    {
        var current = body;

        while (true)
        {
            switch (current)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    current = parenthesized.Expression;
                    continue;

                case InvocationExpressionSyntax call
                    when model.GetSymbolInfo(call, token).Symbol is IMethodSymbol called
                         && called.GetAttributes().Any(x => x.AttributeClass?.ToDisplayString() == Attribute):
                    return call.Expression switch
                    {
                        IdentifierNameSyntax => call,
                        MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax or BaseExpressionSyntax } => call,
                        MemberAccessExpressionSyntax access
                            when model.GetSymbolInfo(access.Expression, token).Symbol is INamedTypeSymbol => call,
                        _ => null
                    };

                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access }:
                    current = access.Expression;
                    continue;

                default:
                    return null;
            }
        }
    }

    /// <summary>A terminal applied straight to a call of an attributed method, or null when this is not one.</summary>
    /// <remarks>
    /// A terminal given a predicate is not one: its lambda reads values the method does not take,
    /// and <c>FGQL018</c> says so. Neither is a call whose sites cannot be intercepted.
    /// </remarks>
    private static CallPair? Call(GeneratorSyntaxContext context, CancellationToken token)
    {
        var terminal = (InvocationExpressionSyntax)context.Node;
        var access = (MemberAccessExpressionSyntax)terminal.Expression;
        var model = context.SemanticModel;

        if (model.GetSymbolInfo(terminal, token).Symbol is not IMethodSymbol reducer
            || !IsTerminal(reducer)
            || !_terminals.TryGetValue(reducer.Name, out var kind)
            || terminal.ArgumentList.Arguments.Any(argument => argument.Expression is LambdaExpressionSyntax))
            return null;

        // The operators written between the call and its terminal, first applied first, down to
        // the call itself. Only a method marked as a chain is intercepted.
        var operators = new List<(InvocationExpressionSyntax Call, IMethodSymbol Operator)>();
        var current = Unwrapped(access.Expression);

        while (current is InvocationExpressionSyntax call
               && model.GetSymbolInfo(call, token).Symbol is IMethodSymbol called
               && !Marked(called))
        {
            if (!IsSiteOperator(called) || call.Expression is not MemberAccessExpressionSyntax applied)
                return null;

            operators.Insert(0, (call, called));
            current = Unwrapped(applied.Expression);
        }

        if (current is not InvocationExpressionSyntax source
            || model.GetSymbolInfo(source, token).Symbol is not IMethodSymbol method
            || !Marked(method))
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

        return new CallPair(
            method.OriginalDefinition.ToDisplayString(_key),
            reducer.Name,
            kind,
            sourceSite.GetInterceptsLocationAttributeSyntax(),
            terminalSite.GetInterceptsLocationAttributeSyntax(),
            LocationInfo.From(access.Name.GetLocation()),
            reducer.ReturnType.ToDisplayString(_signature),
            string.Join(", ", parameters),
            cancellation,
            reducer.Name != QueryString,
            operators.Count == 0 ? null : Site(method, operators, access.Expression, model, token));
    }

    private static bool Marked(IMethodSymbol method)
        => method.GetAttributes().Any(x => x.AttributeClass?.ToDisplayString() == Attribute);

    private static ExpressionSyntax Unwrapped(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
            expression = parenthesized.Expression;

        return expression;
    }

    /// <summary>
    /// Whether an operator may be written between a query method's call and its terminal.
    /// </summary>
    /// <remarks>
    /// The ones a chain is compiled from and that hand back a queryable: filtering, ordering,
    /// projecting and paging. The rest of <c>Queryable</c> is refused in a method's chain, and is
    /// left alone here so the analyzer's message about it is the one read.
    /// </remarks>
    internal static bool IsSiteOperator(IMethodSymbol method)
        => QueryChainReader.Outermost(method.ContainingType)?.ToDisplayString() switch
        {
            "System.Linq.Queryable" => method.Name is "Where" or "OrderBy" or "OrderByDescending" or "ThenBy"
                or "ThenByDescending" or "Select" or "Take" or "Skip",
            "Feather.GraphQL.Linq.Filtering.GraphQLWhereExtensions" => true,
            _ => false
        };

    /// <summary>
    /// What a call's own operators make of the method's query, and what has to be read where they
    /// are written to send it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The method's chain is read as it is for the method itself, and the call's operators applied
    /// after it, as one more layer. A value one of them reads is neither a parameter of the method
    /// nor anything the build knows, so it is a value of the call's: named after what it was
    /// written as, and read where the call is.
    /// </para>
    /// <para>
    /// A value an operator takes outright — <c>Take(size)</c> — is its argument. One a lambda reads
    /// is read out of the expression tree the C# compiler builds for it, which only works for a
    /// value it captured as written: a local, a parameter, a field or property of one, or a static.
    /// Anything else, a call above all, is refused with a request to put it in a local first.
    /// </para>
    /// </remarks>
    private static CallSite? Site(
        IMethodSymbol method,
        List<(InvocationExpressionSyntax Call, IMethodSymbol Operator)> operators,
        ExpressionSyntax receiver,
        SemanticModel model,
        CancellationToken token)
    {
        var first = LocationInfo.From((operators[0].Call.Expression as MemberAccessExpressionSyntax)?.Name.GetLocation());

        CallSite Declined(Decline decline)
            => new(null, decline, first, "", EquatableArray<SiteOperator>.Empty, EquatableArray<SiteValue>.Empty);

        method = method.OriginalDefinition;

        if (method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(token) is not MethodDeclarationSyntax declaration
            || Chain(declaration) is not { } body)
            return null;

        var methodModel = declaration.SyntaxTree == model.SyntaxTree
            ? model
            : model.Compilation.GetSemanticModel(declaration.SyntaxTree);

        // The method's own chain. One that cannot be read is reported at the method.
        var layers = new List<ChainLayer>();

        if (Read(method, declaration, body, methodModel, null, layers, token, new Refusals(), out _) is not { } based)
            return null;

        // What the call's lambdas read, by the path each was written as.
        var captured = new Dictionary<string, (SiteValue Value, int Operator, string Argument, EquatableArray<string> Path)>();
        var taken = new HashSet<string>(method.Parameters.Select(p => p.Name).Concat(_generatedLocals), StringComparer.Ordinal);

        Value? Capture(ExpressionSyntax expression)
        {
            int index = operators.FindIndex(o => o.Call.ArgumentList.Span.Contains(expression.Span));

            if (index < 0)
                return null;

            var (call, op) = operators[index];

            // An argument that is itself the value is handed to the replacement as it is.
            if (expression.Parent is ArgumentSyntax { Parent: ArgumentListSyntax list } outright && list.Parent == call)
            {
                int position = list.Arguments.IndexOf(outright);

                if (position < 0 || position >= op.Parameters.Length)
                    return null;

                // Named after what it was written as, when that is a name: Take(size) is $size.
                string called = Path(expression, model, token) is { } written ? Named(written) : op.Parameters[position].Name;

                return Captured("arg" + index + "_" + position, called, [], expression, index, op.Parameters[position].Name);
            }

            // The operator's own lambda, which a value inside a nested one — r => r.Reviewer == critic
            // inside b => b.Reviews.Any(…) — is captured by too, and read through.
            var lambda = expression.Ancestors().OfType<LambdaExpressionSyntax>()
                .FirstOrDefault(candidate => candidate.Parent is ArgumentSyntax { Parent: ArgumentListSyntax list } && list.Parent == call);

            if (lambda?.Parent is not ArgumentSyntax { Parent: ArgumentListSyntax owner } holder
                || Path(expression, model, token) is not { } path)
                return null;

            int argument = owner.Arguments.IndexOf(holder);

            if (argument < 0 || argument >= op.Parameters.Length)
                return null;

            // A static is found under its type's name, and named after the member alone.
            bool isStatic = model.GetSymbolInfo(expression, token).Symbol is { IsStatic: true };
            string name = Named(isStatic ? path.GetRange(1, path.Count - 1) : path);

            return Captured(string.Join(".", path), name, path, expression, index, op.Parameters[argument].Name);
        }

        Value? Captured(string key, string name, List<string> path, ExpressionSyntax expression, int index, string argument)
        {
            if (model.GetTypeInfo(expression, token).Type is not { TypeKind: not TypeKind.Error } type)
                return null;

            if (!captured.TryGetValue(key, out var known))
            {
                string unique = name;

                for (int n = 2; !taken.Add(unique); n++)
                    unique = name + n.ToString(System.Globalization.CultureInfo.InvariantCulture);

                known = (new SiteValue(unique, type.ToDisplayString(_signature)), index, argument, EquatableArray.From(path));
                captured[key] = known;
            }

            return new Parameter(known.Value.Name, known.Value.Type, GraphQLTypeFacts.ScalarName(type));
        }

        var unread = new Refusals();
        var site = new ChainLayer(method, receiver, model, null, Capture);

        if (QueryChainReader.ReadOver(based, (InvocationExpressionSyntax)Unwrapped(SourceOf(operators[0].Call)), receiver,
                model, token, unread) is not { } facts)
            return Declined(Decline.From(unread.First, "the operators applied to the call could not be read"));

        if (facts.SetsFilterProvider && facts.HasFilter)
            return Declined(new Decline("its options name a filter dialect other than the one this writes", null));

        if (facts.HasOpaqueOrdering)
            return Declined(new Decline("an ordering applied to the call is not a key selector written there", null));

        if (ChainFolder.Fold(facts, new ChainLayers(layers, site), token, out var unfolded) is not { } folded)
            return Declined(unfolded!);

        if (QueryTokenizer.Tokenize(folded, method.Name, model, token, out var untokenized) is not { } tree)
            return Declined(untokenized!);

        // Only what the query ended up reading is read at the call.
        var used = Used(tree);
        var values = new List<SiteValue>();
        var fills = operators.Select(_ => new List<SiteFill>()).ToList();

        foreach (var (value, index, argument, path) in captured.Values.OrderBy(c => c.Value.Name, StringComparer.Ordinal))
        {
            if (!used.Contains(value.Name))
                continue;

            fills[index].Add(new SiteFill(values.Count, argument, path));
            values.Add(value);
        }

        var replaced = new List<SiteOperator>();

        for (int i = 0; i < operators.Count; i++)
        {
            var (call, op) = operators[i];

            if (model.GetInterceptableLocation(call, token) is not { } where
                || Element(op.ReturnType) is not { } produced
                || model.GetTypeInfo(Unwrapped(SourceOf(call)), token).Type is not { } incoming
                || Element(incoming) is not { } consumed)
                return null;

            string queryable = op.Name.StartsWith("ThenBy", StringComparison.Ordinal)
                ? "global::System.Linq.IOrderedQueryable<"
                : "global::System.Linq.IQueryable<";

            var parameters = new List<string>();

            foreach (var parameter in op.Parameters)
            {
                if (Default(parameter) is not { } rendered)
                    return null;

                parameters.Add(rendered);
            }

            replaced.Add(new SiteOperator(
                where.GetInterceptsLocationAttributeSyntax(),
                op.Name,
                queryable + consumed.ToDisplayString(_signature) + ">",
                op.ReturnType.ToDisplayString(_signature),
                produced.ToDisplayString(_signature),
                string.Join(", ", parameters),
                EquatableArray.From(fills[i])));
        }

        var last = operators[operators.Count - 1].Operator;

        return new CallSite(
            tree,
            null,
            first,
            Element(last.ReturnType)!.ToDisplayString(_signature),
            EquatableArray.From(replaced),
            EquatableArray.From(values));
    }

    /// <summary>Locals the terminal's replacement declares, which a value read at the call must not be named.</summary>
    private static readonly string[] _generatedLocals = ["body", "rows", "source", "reply", "total", "i"];

    /// <summary>The receiver an operator is applied to.</summary>
    private static ExpressionSyntax SourceOf(InvocationExpressionSyntax call)
        => ((MemberAccessExpressionSyntax)call.Expression).Expression;

    /// <summary>What a queryable holds.</summary>
    private static ITypeSymbol? Element(ITypeSymbol type)
        => type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named
           && named.ConstructedFrom.ToDisplayString(_qualified) is "global::System.Linq.IQueryable<T>"
               or "global::System.Linq.IOrderedQueryable<T>"
            ? named.TypeArguments[0]
            : null;

    /// <summary>
    /// A value a call site's lambda captured, as the path it is written as, or null when it is not
    /// one the expression tree can be read back for.
    /// </summary>
    /// <remarks>
    /// A local or a parameter of the method the call is in, then fields and properties read through
    /// it; an instance member of the type, bare or through <c>this</c>; or a static, under its type's
    /// name. The lambda's own parameters are the rows, not values.
    /// </remarks>
    private static List<string>? Path(ExpressionSyntax expression, SemanticModel model, CancellationToken token)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                return Path(parenthesized.Expression, model, token);

            // The name in `x.Name` is not a value on its own: the member access is.
            case IdentifierNameSyntax identifier
                when identifier.Parent is MemberAccessExpressionSyntax owner && owner.Name == identifier:
                return null;

            case IdentifierNameSyntax identifier:
                return model.GetSymbolInfo(identifier, token).Symbol switch
                {
                    ILocalSymbol local => [local.Name],
                    IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: not MethodKind.AnonymousFunction } } parameter
                        => [parameter.Name],
                    IFieldSymbol or IPropertySymbol when model.GetSymbolInfo(identifier, token).Symbol is { IsStatic: true } member
                        => [member.ContainingType.Name, member.Name],
                    IFieldSymbol or IPropertySymbol => [identifier.Identifier.ValueText],
                    _ => null
                };

            case MemberAccessExpressionSyntax access:
            {
                if (model.GetSymbolInfo(access, token).Symbol is not { Kind: SymbolKind.Field or SymbolKind.Property } member)
                    return null;

                if (member.IsStatic)
                    return [member.ContainingType.Name, member.Name];

                if (access.Expression is ThisExpressionSyntax)
                    return [member.Name];

                if (Path(access.Expression, model, token) is not { } path)
                    return null;

                path.Add(member.Name);
                return path;
            }

            default:
                return null;
        }
    }

    /// <summary>What a value read at the call is called: its path, run together.</summary>
    private static string Named(List<string> path)
    {
        var builder = new StringBuilder();

        foreach (string step in path)
        {
            string plain = step.TrimStart('_');

            if (plain.Length == 0)
                continue;

            builder.Append(builder.Length == 0 ? char.ToLowerInvariant(plain[0]) : char.ToUpperInvariant(plain[0]))
                .Append(plain, 1, plain.Length - 1);
        }

        return builder.Length > 0 ? builder.ToString() : "value";
    }

    /// <summary>The names of every parameter a query reads.</summary>
    private static HashSet<string> Used(QueryTree tree)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);

        void Value(Value? value)
        {
            if (value is Parameter parameter)
                used.Add(parameter.Name);
        }

        void Node(FilterNode node)
        {
            switch (node)
            {
                case FilterCompare compare: Value(compare.Value); break;
                case FilterIn @in: Value(@in.Values); break;
                case FilterSuperset superset: Value(superset.Values); break;
                case FilterQuantified quantified:
                    foreach (var inner in quantified.Element.Terms)
                        Node(inner);
                    break;
                case FilterList list:
                    foreach (var filter in list.Filters)
                    foreach (var inner in filter.Terms)
                        Node(inner);
                    break;
                case FilterRaw raw:
                    foreach (var part in raw.Parts)
                        Value(part.Parameter);
                    break;
            }
        }

        if (tree.Filter is { } filter)
        {
            foreach (var term in filter.Terms)
                Node(term);
        }

        Value(tree.Page.Take);
        Value(tree.Page.Skip);

        return used;
    }

    /// <summary>Whether a method is one of the terminals a compiled call can end in.</summary>
    /// <remarks>
    /// The async terminals, and <c>ToGraphQLQuery</c>, which is declared on its own because it
    /// is the one that sends nothing.
    /// </remarks>
    internal static bool IsTerminal(IMethodSymbol method)
        => QueryChainReader.Outermost(method.ContainingType)?.ToDisplayString() switch
        {
            AsyncExtensions => true,
            QueryStringExtensions => method.Name == QueryString,
            _ => false
        };

    /// <summary>
    /// The third pass: plans each terminal a caller applied, reports what cannot be compiled, and
    /// writes the files.
    /// </summary>
    private static void Emit(
        SourceProductionContext context,
        ImmutableArray<QueryMethod> sources,
        ImmutableArray<CallPair> pairs)
    {
        if (sources.IsDefaultOrEmpty)
            return;

        var called = pairs.Distinct()
            .GroupBy(pair => pair.Key)
            .ToDictionary(group => group.Key, group => group.ToList());

        foreach (var source in sources.Distinct())
        {
            if (source.Declined is { } declined)
                Report(context, ChainDiagnostics.NotCompiled, declined.Where ?? source.Where, source.Name, declined.Reason);
            else if (source.Unsent is { } unsent && !OnlyPrinted(source))
                Report(context, ChainDiagnostics.NotSent, unsent.Where ?? source.Where, source.Name, unsent.Reason);
        }

        // A method whose every call only asks for its document needs nowhere to send it, so a type
        // with no acceptor is not an error for it. One nobody calls is still told, since an
        // acceptor is what every other terminal will need.
        bool OnlyPrinted(QueryMethod source)
            => called.TryGetValue(source.Key, out var calls) && calls.All(pair => !pair.Sends);

        var written = new List<QueryMethod>();

        // A file each, rather than one file for all of them. A compiled projection is the
        // author's own source, so the file it lands in has to carry the imports its own file had
        // — and two queries from two files may import names that collide.
        int index = 0;
        foreach (var source in sources.Distinct()
                     .Where(x => x.Tree is not null && called.ContainsKey(x.Key))
                     .OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            // Only the terminals a caller applied are planned, and one the chain cannot serve is
            // reported where it was asked for: the same chain may be good under every other.
            var variants = new Dictionary<ResultKind, Variant>();
            var sited = new Dictionary<CallPair, Variant>();
            var usable = new List<CallPair>();

            foreach (var pair in called[source.Key])
            {
                // Sending with nowhere to send to was reported at the method.
                if (pair.Sends && source.Unsent is not null)
                    continue;

                // Operators of the call's own make a query of their own, planned on its own.
                if (pair.Site is { } site)
                {
                    if (site.Declined is { } unsited)
                    {
                        Report(context, ChainDiagnostics.NotCompiled, unsited.Where ?? site.Where, source.Name,
                            "where it is called, " + unsited.Reason);
                        continue;
                    }

                    var own = QueryPlanner.Plan(site.Tree!, pair.Kind);

                    if (own.Declined is { } undone)
                    {
                        Report(context, ChainDiagnostics.NotCompiled, undone.Where ?? site.Where, source.Name,
                            "with " + pair.Terminal + " where it is called, " + undone.Reason);
                        continue;
                    }

                    sited[pair] = own;
                    usable.Add(pair);
                    continue;
                }

                if (!variants.TryGetValue(pair.Kind, out var variant))
                    variants[pair.Kind] = variant = QueryPlanner.Plan(source.Tree!, pair.Kind);

                if (variant.Declined is not { } declined)
                {
                    usable.Add(pair);
                    continue;
                }

                Report(context, ChainDiagnostics.NotCompiled, declined.Where ?? source.Where, source.Name,
                    "with " + pair.Terminal + ", " + declined.Reason);
            }

            if (usable.Count == 0)
                continue;

            context.AddSource(
                "GraphQLCompiledQuery" + index + ".g.cs",
                SourceText.From(QueryEmitter.File(source, usable, variants, sited, index), Encoding.UTF8));

            if (usable.Any(pair => pair.Sends))
                written.Add(source);

            index++;
        }

        // One sender per type, however many of its queries were compiled.
        foreach (var owner in written.GroupBy(source => source.Owner))
        {
            var first = owner.First();

            context.AddSource(
                "GraphQLAcceptor." + QueryEmitter.Hint(first) + ".g.cs",
                SourceText.From(QueryEmitter.Stub(first), Encoding.UTF8));
        }
    }

    private static void Report(
        SourceProductionContext context, DiagnosticDescriptor descriptor, LocationInfo? where, string name, string reason)
        => context.ReportDiagnostic(Diagnostic.Create(descriptor, where?.ToLocation(), name, reason));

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
}
