using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Feather.GraphQL.Linq.Tests.Base;

/// <summary>
/// One chain put through the compiled-query generator, and what came out of it.
/// </summary>
/// <remarks>
/// <para>
/// The chain is written as C# in the test, from <c>GraphQLQueryable.For</c>, so the compiler
/// checks it where it is written. Its source text is what the generator reads: it is captured
/// from the call and made the body of a <c>[GraphQLQuery]</c> method, with a parameter for each
/// <see cref="Variable{T}"/>, in a type whose acceptor is a <see cref="StringAcceptor"/>.
/// </para>
/// <para>
/// What the generator wrote is then run. <see cref="Document"/> and <see cref="Variables"/> are
/// read from the body the generated code handed to the acceptor, not from the code it was written
/// as, so they are what a transport would send.
/// </para>
/// <code>
/// string name = "Canada";
///
/// var query = new CompiledQuery(GraphQLQueryable.For&lt;Country&gt;("countries").Where(c => c.Name == name))
///     .Variable(name);
///
/// Assert.That(query.Document, Is.EqualTo("query($name: String) { countries(where: { name: { eq: $name } }) { name code } }"));
/// Assert.That(query.Variables, Is.EqualTo("""{"name":"Canada"}"""));
/// </code>
/// </remarks>
internal sealed class CompiledQuery
{
    private readonly string _chain;
    private readonly Type _element;
    private readonly List<(string Declaration, string Name, object? Value)> _variables = [];
    private readonly List<string> _members = [];
    private readonly List<(string Type, string Name, object? Value)> _locals = [];
    private string _terminal = "ToArrayAsync(default)";
    private string _reply = """{"data":null}""";
    private bool _accepts = true;

    private Generated? _generated;
    private Sent? _sent;

    /// <param name="query">The chain, starting from <c>GraphQLQueryable.For</c>, with no terminal.</param>
    /// <param name="chain">Filled in by the compiler; not passed.</param>
    public CompiledQuery(IQueryable query, [CallerArgumentExpression(nameof(query))] string chain = "")
        : this(chain, query.ElementType)
    {
    }

    private CompiledQuery(string chain, Type element)
    {
        _chain = chain;
        _element = element;
    }

    /// <summary>
    /// A chain the test compiles but does not build, for one whose operators refuse to run
    /// anywhere but in a compiled call.
    /// </summary>
    /// <remarks>
    /// The constructor builds the chain it is handed, which is how it learns the element type —
    /// and a chain naming its filter input, say, throws the moment it is built, because nothing
    /// translates one at run time any more. Written as a lambda, the chain is still checked by the
    /// compiler where it is written and still captured as text, and is never run.
    /// </remarks>
    /// <param name="query">The chain, as a lambda taking nothing.</param>
    /// <param name="chain">Filled in by the compiler; not passed.</param>
    public static CompiledQuery Unbuilt<T>(Func<IQueryable<T>> query, [CallerArgumentExpression(nameof(query))] string chain = "")
    {
        const string arrow = "=>";

        string body = chain[(chain.IndexOf(arrow, StringComparison.Ordinal) + arrow.Length)..].Trim();

        return new CompiledQuery(body, typeof(T));
    }

    /// <summary>
    /// A chain given as source text, for one that starts from somewhere a test cannot write as C#
    /// of its own — a call to another query method, declared with <see cref="Declare"/>.
    /// </summary>
    /// <param name="chain">The method's body: the chain, with no terminal.</param>
    public static CompiledQuery Written<T>(string chain) => new(chain, typeof(T));

    // ---- setting up ---------------------------------------------------------------------------

    /// <summary>
    /// A value the chain reads, taken by its method as a parameter of the same name.
    /// </summary>
    /// <remarks>
    /// Pass the local the chain captures. Its name and type become the parameter, and its value
    /// is what the method is called with.
    /// </remarks>
    public CompiledQuery Variable<T>(T value, [CallerArgumentExpression(nameof(value))] string name = "")
        => Add(Name(typeof(T)) + " " + Identifier(name), value);

    /// <summary>
    /// A local of the method that calls the query, which operators written at the call read — not a
    /// parameter of the query method.
    /// </summary>
    public CompiledQuery Local<T>(T value, [CallerArgumentExpression(nameof(value))] string name = "")
    {
        _locals.Add((Name(typeof(T)), Identifier(name), value));

        return Reset();
    }

    /// <summary>The cursor a forward page continues after.</summary>
    public CompiledQuery EndCursor(string? value, [CallerArgumentExpression(nameof(value))] string name = "")
        => Add("[EndCursor] string? " + Identifier(name), value);

    /// <summary>The cursor a backward page continues before.</summary>
    public CompiledQuery StartCursor(string? value, [CallerArgumentExpression(nameof(value))] string name = "")
        => Add("[StartCursor] string? " + Identifier(name), value);

    /// <summary>
    /// A parameter written out in full, for one no local of the test can stand for — a cursor
    /// declared as something other than a string, say.
    /// </summary>
    /// <param name="declaration">The parameter as the method declares it, attributes included.</param>
    /// <param name="value">What the method is called with.</param>
    public CompiledQuery Parameter(string declaration, object? value) => Add(declaration, value);

    /// <summary>
    /// A member of the type the method is declared in, for a constant or a field the chain names
    /// by its bare name.
    /// </summary>
    public CompiledQuery Declare(string member)
    {
        _members.Add(member);

        return Reset();
    }

    /// <summary>The JSON the acceptor answers with, which <see cref="Result"/> is read from.</summary>
    public CompiledQuery Replies(string json)
    {
        _reply = json;
        _sent = null;

        return this;
    }

    public CompiledQuery ToArray() => Ending("ToArrayAsync(default)");

    public CompiledQuery ToList() => Ending("ToListAsync(default)");

    public CompiledQuery First() => Ending("FirstAsync(default)");

    public CompiledQuery FirstOrDefault() => Ending("FirstOrDefaultAsync(default)");

    public CompiledQuery Single() => Ending("SingleAsync(default)");

    public CompiledQuery SingleOrDefault() => Ending("SingleOrDefaultAsync(default)");

    public CompiledQuery Last() => Ending("LastAsync(default)");

    public CompiledQuery LastOrDefault() => Ending("LastOrDefaultAsync(default)");

    public CompiledQuery Any() => Ending("AnyAsync(default)");

    public CompiledQuery Count() => Ending("CountAsync(default)");

    public CompiledQuery LongCount() => Ending("LongCountAsync(default)");

    public CompiledQuery ToPage() => Ending("ToPageAsync(default)");

    public CompiledQuery ToGraphQLQuery() => Ending("ToGraphQLQuery()");

    /// <summary>Places the chain in a type with no <c>[GraphQLQueryAcceptor]</c>.</summary>
    public CompiledQuery WithoutAcceptor()
    {
        _accepts = false;

        return Reset();
    }

    /// <summary>
    /// Any other terminal, written as the call applied to the method's result — one the generator
    /// is expected to refuse, say.
    /// </summary>
    public CompiledQuery Ending(string call)
    {
        _terminal = call;

        return Reset();
    }

    // ---- what the generator made of it --------------------------------------------------------

    /// <summary>The generated query, or null when nothing was written for it.</summary>
    public string? Source => Generate().Source;

    /// <summary>The method the generator added to the declaring type to send it, or null.</summary>
    public string? Sender => Generate().Sender;

    /// <summary>
    /// The query's standard form — the generator's second pass — as text, or null when a pass
    /// declined.
    /// </summary>
    /// <remarks>
    /// What the generator writes the request from. Asserting it says what the query <em>is</em>,
    /// separately from how any one terminal sends it.
    /// </remarks>
    public string? Tree => Phases.Of(Generate().Compiled, "Query").Tree?.ToString();

    /// <summary>Whether the generator compiled the chain.</summary>
    public bool IsCompiled => Source is not null;

    /// <summary>The IDs of what the generator and the analyzers reported, in the order they did.</summary>
    public string[] Diagnostics => [.. Generate().Reported.Select(d => d.Id)];

    /// <summary>The diagnostics themselves, for a case that reads a message or a location.</summary>
    public Diagnostic[] Reported => Generate().Reported;

    /// <summary>Why the chain was not compiled, or null when it was.</summary>
    public string? Declined => Refusal?.GetMessage();

    /// <summary>
    /// The source the refusal underlines, which is what an editor would draw a squiggle under.
    /// It is asserted as text rather than as a position, so that editing the chain does not
    /// move the assertion.
    /// </summary>
    public string? Underlined => Refusal is { } refusal
        ? Squiggle.Under(refusal, Generate().Compiled.SyntaxTrees)
        : null;

    private Diagnostic? Refusal => Generate().Reported.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);

    // ---- what the generated code sent ---------------------------------------------------------

    /// <summary>The GraphQL document the compiled call sends.</summary>
    public string Document => Send().Document;

    /// <summary>The body's <c>variables</c> object as it was written, or null when it has none.</summary>
    public string? Variables => Send().Variables;

    /// <summary>The whole request body.</summary>
    public string Body => Send().Body;

    /// <summary>What the compiled call returned for the <see cref="Replies"/> reply.</summary>
    /// <remarks>Rethrows what the call threw, so that a case reading the result sees why there is none.</remarks>
    public object? Result => Send().Failure is { } failure ? throw failure : Send().Result;

    /// <summary>What the compiled call threw once it had sent, or null when it returned.</summary>
    public Exception? Failure => Send().Failure;

    /// <summary>
    /// What a terminal that sends nothing returned — <c>ToGraphQLQuery</c>'s document — asserting
    /// on the way that nothing was sent.
    /// </summary>
    public string? Printed
    {
        get
        {
            var generated = Generate();

            Assert.That(generated.Source, Is.Not.Null,
                $"the chain was not compiled: {Declined ?? string.Join(", ", Diagnostics)}");

            var acceptor = new StringAcceptor { Reply = _reply };
            object? result = Run(generated, acceptor);

            Assert.That(acceptor.Sent, Is.Null, "a terminal that only prints its document sent it");

            return (string?)result;
        }
    }

    // ---- the work -----------------------------------------------------------------------------

    private CompiledQuery Add(string declaration, object? value)
    {
        _variables.Add((declaration, declaration.Split(' ')[^1], value));

        return Reset();
    }

    private CompiledQuery Reset()
    {
        _generated = null;
        _sent = null;

        return this;
    }

    private sealed record Generated(string? Source, string? Sender, Diagnostic[] Reported, Compilation Compiled);

    private sealed record Sent(string Body, string Document, string? Variables, object? Result, Exception? Failure);

    /// <summary>The type the chain is placed in.</summary>
    /// <remarks>
    /// <c>Invoke</c> holds the pair the generator replaces — the call, and the terminal applied to
    /// it — and is what <see cref="Send"/> runs, with the acceptor it should send to.
    /// </remarks>
    private string Snippet()
    {
        string parameters = string.Join(", ", _variables.Select(v => v.Declaration));
        string arguments = string.Join(", ", _variables.Select(v => v.Name));
        string invoke = string.Concat(_variables.Select(v => ", " + Plain(v.Declaration)))
            + string.Concat(_locals.Select(l => ", " + l.Type + " __" + l.Name));
        string locals = string.Concat(_locals.Select(l => l.Type + " " + l.Name + " = __" + l.Name + ";\n        "));

        return $$"""
            using System;
            using System.Linq;
            using System.Threading;
            using System.Threading.Tasks;
            using Feather.GraphQL;
            using Feather.GraphQL.Linq;
            using Feather.GraphQL.Linq.Filtering;
            using Feather.GraphQL.Linq.Query;
            using Feather.GraphQL.Linq.Tests;
            using Feather.GraphQL.Linq.Tests.Base;
            using Feather.GraphQL.Tests.Models.Bookstore;

            public static partial class Snippet
            {
                {{(_accepts ? "[GraphQLQueryAcceptor]\n    private static StringAcceptor _acceptor = new();" : "")}}

                {{string.Join("\n\n    ", _members)}}

                [GraphQLQuery]
                private static IQueryable<{{Name(_element)}}> Query({{parameters}})
                    => {{_chain}};

                public static object Invoke(StringAcceptor acceptor{{invoke}})
                {
                    {{(_accepts ? "_acceptor = acceptor;" : "_ = acceptor;")}}
                    {{locals}}

                    return Query({{arguments}}).{{_terminal}};
                }
            }
            """;
    }

    private Generated Generate()
    {
        if (_generated is not null)
            return _generated;

        // The same opt-in the package ships, because what is generated is an interceptor and a
        // compilation without it rejects every one of them.
        var parse = new CSharpParseOptions(LanguageVersion.Preview)
            .WithFeatures([new KeyValuePair<string, string>(
                "InterceptorsNamespaces", "Feather.GraphQL.Linq.Generated")]);

        var compilation = CSharpCompilation.Create(
            "Compiled" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(Snippet(), parse, path: "Snippet.cs")],
            SnippetReferences.All(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        Assert.That(Errors(compilation), Is.Empty,
            "the snippet did not compile — every local the chain reads needs a Variable(...), "
            + "and every member it names needs a Declare(...) or a public home in this assembly");

        CSharpGeneratorDriver
            .Create([new CompiledQueryGenerator().AsSourceGenerator()], parseOptions: parse)
            .RunGeneratorsAndUpdateCompilation(compilation, out var compiled, out var generated);

        // Reading the generated text cannot tell whether it compiles, so it is checked for every
        // case rather than only the ones that think to ask.
        Assert.That(Errors(compiled), Is.Empty, "the generated code did not compile");

        var analyzed = compilation
            .WithAnalyzers([new CompilableQueryAnalyzer()])
            .GetAnalyzerDiagnosticsAsync()
            .GetAwaiter()
            .GetResult();

        var trees = compiled.SyntaxTrees.Skip(1).Select(tree => (Path: Path.GetFileName(tree.FilePath), Text: tree.ToString())).ToList();

        return _generated = new Generated(
            trees.FirstOrDefault(t => t.Path.StartsWith("GraphQLCompiledQuery", StringComparison.Ordinal)).Text,
            trees.FirstOrDefault(t => t.Path.StartsWith("GraphQLAcceptor", StringComparison.Ordinal)).Text,
            [.. generated, .. analyzed],
            compiled);
    }

    /// <summary>Loads what was generated and runs the pair against an acceptor that keeps what it is sent.</summary>
    private Sent Send()
    {
        if (_sent is not null)
            return _sent;

        var generated = Generate();

        Assert.That(generated.Source, Is.Not.Null,
            $"the chain was not compiled, so nothing was sent: {Declined ?? string.Join(", ", Diagnostics)}");

        var acceptor = new StringAcceptor { Reply = _reply };

        object? result = null;
        Exception? failure = null;

        try
        {
            var task = (Task)Run(generated, acceptor)!;
            task.GetAwaiter().GetResult();
            result = task.GetType().GetProperty("Result")?.GetValue(task);
        }
        catch (TargetInvocationException thrown) when (thrown.InnerException is { } inner)
        {
            failure = inner;
        }
        catch (Exception thrown)
        {
            failure = thrown;
        }

        Assert.That(acceptor.Sent, Is.Not.Null, $"the compiled call sent nothing: {failure}");

        using var body = JsonDocument.Parse(acceptor.Sent!);

        return _sent = new Sent(
            acceptor.Sent!,
            body.RootElement.GetProperty("query").GetString()!,
            body.RootElement.TryGetProperty("variables", out var variables) ? variables.GetRawText() : null,
            result,
            failure);
    }

    /// <summary>Loads what was generated and calls the pair, handing it the acceptor to send to.</summary>
    private object? Run(Generated generated, StringAcceptor acceptor)
    {
        using var image = new MemoryStream();
        var emitted = generated.Compiled.Emit(image);

        Assert.That(emitted.Success, Is.True,
            string.Join("; ", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));

        image.Position = 0;

        var context = new Sharing();

        try
        {
            var invoke = context.LoadFromStream(image).GetType("Snippet")!
                .GetMethod("Invoke", BindingFlags.Public | BindingFlags.Static)!;

            return invoke.Invoke(null, [acceptor, .. _variables.Select(v => v.Value), .. _locals.Select(l => l.Value)]);
        }
        finally
        {
            context.Unload();
        }
    }

    /// <summary>
    /// A load context for the generated assembly that resolves everything else through the one the
    /// tests run in, so that the acceptor it is handed is the type it takes.
    /// </summary>
    /// <remarks>
    /// The test runner loads the tests into a context of their own rather than the default one,
    /// and a type loaded twice is two types.
    /// </remarks>
    private sealed class Sharing() : AssemblyLoadContext("CompiledQuery", isCollectible: true)
    {
        private static readonly AssemblyLoadContext _tests = GetLoadContext(typeof(CompiledQuery).Assembly)!;

        protected override Assembly? Load(AssemblyName name) => _tests.LoadFromAssemblyName(name);
    }

    private static string[] Errors(Compilation compilation)
        => [.. compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.ToString())];

    /// <summary>A parameter declaration without its attribute, for the method that only passes it on.</summary>
    private static string Plain(string declaration)
        => declaration.StartsWith('[') ? declaration[(declaration.IndexOf(']') + 1)..].TrimStart() : declaration;

    /// <summary>A captured argument is only a parameter name if it is a bare name.</summary>
    private static string Identifier(string name)
    {
        if (!SyntaxFacts.IsValidIdentifier(name))
        {
            throw new ArgumentException(
                $"'{name}' is not a name; pass the local the chain reads, so that it can become a parameter of the same name");
        }

        return name;
    }

    /// <summary>A type as C# writes it, qualified so that it means the same thing in the snippet.</summary>
    private static string Name(Type type)
    {
        if (type.IsArray)
            return Name(type.GetElementType()!) + "[" + new string(',', type.GetArrayRank() - 1) + "]";

        if (Nullable.GetUnderlyingType(type) is { } underlying)
            return Name(underlying) + "?";

        if (Keywords.TryGetValue(type, out string? keyword))
            return keyword;

        if (type.IsDefined(typeof(CompilerGeneratedAttribute), false))
        {
            throw new InvalidOperationException(
                $"'{type}' has no name the method could return; project into a named type");
        }

        string name = "global::" + (type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName!.Replace('+', '.');

        if (!type.IsGenericType)
            return name;

        return name[..name.IndexOf('`')] + "<" + string.Join(", ", type.GetGenericArguments().Select(Name)) + ">";
    }

    private static readonly Dictionary<Type, string> Keywords = new()
    {
        [typeof(bool)] = "bool",
        [typeof(byte)] = "byte",
        [typeof(char)] = "char",
        [typeof(decimal)] = "decimal",
        [typeof(double)] = "double",
        [typeof(float)] = "float",
        [typeof(int)] = "int",
        [typeof(long)] = "long",
        [typeof(object)] = "object",
        [typeof(short)] = "short",
        [typeof(string)] = "string",
    };
}

/// <summary>What every declining case asserts, written once.</summary>
internal static class CompiledQueryAssert
{
    /// <summary>
    /// Asserts the chain was left alone and that <c>FGQL015</c>, and only it, said so — and, where
    /// they are given, that the reason names what was wrong and the diagnostic underlines the part
    /// of the chain it is about.
    /// </summary>
    /// <remarks>
    /// Declining is not a failure the compiler can be left to notice: nothing is written, and
    /// nothing else runs the chain. An attribute that silently does nothing is the failure mode
    /// this whole surface has to avoid, so both halves are asserted every time.
    /// </remarks>
    public static void Declines(CompiledQuery query, string? says = null, string? at = null)
    {
        Assert.Multiple(() =>
        {
            Assert.That(query.IsCompiled, Is.False, "a chain outside the compiled subset was compiled anyway");
            Assert.That(query.Diagnostics, Is.EqualTo(new[] { "FGQL015" }));

            if (says is not null)
                Assert.That(query.Declined, Does.Contain(says));

            if (at is not null)
                Assert.That(query.Underlined, Is.EqualTo(at));
        });
    }
}
