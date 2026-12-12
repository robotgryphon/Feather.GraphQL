using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Feather.GraphQL.Linq.Analyzers.Tests;

/// <summary>
/// Where a compiled query is declared, where it is sent, and how it has to be called.
/// </summary>
/// <remarks>
/// <para>
/// A compiled query is a pair: the call to a <c>[GraphQLQuery]</c> method, and the async terminal
/// applied straight to it. Both are replaced, and the request goes to the declaring type's
/// <c>[GraphQLQueryAcceptor]</c>. Everything here is about the shape around a chain rather than
/// the chain — the type it is declared in, the member it is sent through, the code that calls it
/// — which is why these cases write the whole type out instead of going through
/// <see cref="CompiledQuery"/>, whose type is always the one that works.
/// </para>
/// <para>
/// Each of the rules is reported rather than left to the compiler, because breaking one does not
/// fail a build on its own: a query nothing intercepts runs its real body, which builds a
/// queryable nothing can run, and the first anyone hears of it is a throw.
/// </para>
/// </remarks>
[TestFixture]
public class CompiledQueryCallTests
{
    /// <summary>
    /// A method called twice is compiled once, with both calls and both terminals pointing at it.
    /// </summary>
    [Test]
    public void Every_call_to_a_compiled_method_is_replaced()
    {
        var run = Run("""
            [GraphQLQuery]
            private static IQueryable<Country> ByName(string name)
                => GraphQLQueryable.For<Country>("countries").Where(c => c.Name == name);

            public static async Task Run()
            {
                _ = await ByName("a").ToArrayAsync();
                _ = await ByName("b").ToArrayAsync();
            }
            """);

        Assert.Multiple(() =>
        {
            // Two calls and two terminals, each an interceptor of its own site.
            Assert.That(Occurrences(run.Source, "InterceptsLocationAttribute(1,"), Is.EqualTo(4));

            // One replacement for the calls and one for the terminal, however many sites each has.
            Assert.That(Occurrences(run.Source, "public static async"), Is.EqualTo(1));
            Assert.That(run.Diagnostics, Is.Empty);
        });
    }

    /// <summary>Nothing to intercept, so nothing is written — and nothing is wrong either.</summary>
    [Test]
    public void A_compiled_method_nobody_calls_emits_nothing()
    {
        var run = Run("""
            [GraphQLQuery]
            private static IQueryable<Country> All()
                => GraphQLQueryable.For<Country>("countries");
            """);

        Assert.Multiple(() =>
        {
            Assert.That(run.Source, Is.Null);
            Assert.That(run.Sender, Is.Null);
            Assert.That(run.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// The terminal is the caller's, and what the caller does with its answer stays the caller's.
    /// </summary>
    /// <remarks>
    /// What is written after the await runs client-side over the answer, so there is nothing for
    /// the compiler to do with it: it is ordinary code in the caller's own method, and the pair in
    /// front of it is replaced exactly as it would be on its own.
    /// </remarks>
    [Test]
    public void The_callers_code_after_the_await_is_its_own()
    {
        var run = Run("""
            [GraphQLQuery]
            private static IQueryable<string[]> Names()
                => GraphQLQueryable.For<Continent>("continents")
                    .Select(c => c.Countries.Select(n => n.Name).ToArray());

            public static async Task<string[]> Run()
                => (await Names().ToArrayAsync()).SelectMany(x => x).ToArray();
            """);

        Assert.Multiple(() =>
        {
            Assert.That(run.Source, Does.Contain("{ continents { countries { name } } }"));
            Assert.That(run.Source, Does.Not.Contain("SelectMany"));
            Assert.That(run.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// One attribute, two kinds of query, told apart by the method's own shape.
    /// </summary>
    /// <remarks>
    /// A document on a partial method is implemented from the document; a body is compiled from
    /// the chain. Nothing about the attribute says which — the method does, which is what makes
    /// one attribute enough. Both generators run here, because the interesting claim is that each
    /// takes the shape that is its own and leaves the other alone.
    /// </remarks>
    [Test]
    public void One_attribute_sends_each_shape_to_its_own_generator()
    {
        var run = Run("""
            [GraphQLQuery("query { countries { name } }")]
            public static partial Task<Country[]> Written(CancellationToken token);

            [GraphQLQuery]
            public static IQueryable<Country> Composed()
                => GraphQLQueryable.For<Country>("countries").Where(c => c.Name == "x");

            public static async Task Run()
            {
                _ = await Written(default);
                _ = await Composed().ToArrayAsync();
            }
            """,
            documents: true);

        Assert.Multiple(() =>
        {
            // The document became the partial method's body, and nothing intercepted its calls.
            Assert.That(run.Declared, Does.Contain("partial global::System.Threading.Tasks.Task"));
            Assert.That(run.Declared, Does.Contain("Written("));

            // Named for the method rather than searched for as a word: the compiled file writes
            // `body.Written`, which is not this method and never was.
            Assert.That(run.Source, Does.Not.Contain("Written("));

            // The chain became an interceptor, and the document generator left it alone.
            Assert.That(run.Source, Does.Contain("InterceptsLocationAttribute"));
            Assert.That(run.Declared, Does.Not.Contain("Composed"));

            Assert.That(run.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// The shape this surface used to have — the method awaiting its own terminal — is refused
    /// with the shape it has now.
    /// </summary>
    /// <remarks>
    /// Saying only that the return type is wrong would leave the author to work out what the
    /// right one is and where the terminal went; the reason says both.
    /// </remarks>
    [Test]
    public void A_method_that_awaits_its_own_terminal_is_told_the_shape_that_works()
    {
        var run = Run("""
            [GraphQLQuery]
            private static Task<Country[]> ByName(string name, CancellationToken token)
                => GraphQLQueryable.For<Country>("countries").Where(c => c.Name == name).ToArrayAsync(token);

            // Called the old way too: the declaration's error says everything, so the call adds
            // no FGQL018 of its own.
            public static Task<Country[]> Caller() => ByName("x", default);
            """);

        Assert.Multiple(() =>
        {
            Assert.That(run.Source, Is.Null);
            Assert.That(run.Diagnostics, Is.EqualTo(new[] { "FGQL015" }));
            Assert.That(run.Reported[0].GetMessage(), Does.Contain("returns the IQueryable<T> it builds"));
            Assert.That(run.Reported[0].GetMessage(), Does.Contain("ByCode(code).FirstAsync(token)"));
        });
    }

    /// <summary>
    /// A body that also does something would have that something skipped, since the call this
    /// replaces is the call that would have run it.
    /// </summary>
    [Test]
    public void A_body_that_is_more_than_the_chain_declines()
    {
        var run = Run("""
            [GraphQLQuery]
            private static IQueryable<Country> Logged()
            {
                Console.WriteLine("about to query");
                return GraphQLQueryable.For<Country>("countries");
            }

            public static Task<Country[]> Run() => Logged().ToArrayAsync();
            """);

        Assert.Multiple(() =>
        {
            Assert.That(run.Source, Is.Null);
            Assert.That(run.Diagnostics, Is.EqualTo(new[] { "FGQL015" }));
            Assert.That(run.Reported[0].GetMessage(), Does.Contain("its body is more than the chain it stands for"));
        });
    }

    // ---- how a compiled query has to be called (FGQL018) -----------------------------------

    /// <summary>
    /// An operator between the call and its terminal is one the document was written without.
    /// </summary>
    /// <remarks>
    /// The document is the method's chain and nothing else, so a <c>Where</c> applied to the call
    /// would be dropped if the pair were replaced — and is not part of a pair if it is not. Either
    /// way the filter the caller wrote would not run, so it is refused where it is written.
    /// </remarks>
    [Test]
    public void An_operator_between_the_call_and_its_terminal_is_reported()
    {
        var run = Run("""
            [GraphQLQuery]
            private static IQueryable<Country> All()
                => GraphQLQueryable.For<Country>("countries");

            public static Task<Country[]> Run() => All().Where(c => c.Name == "x").ToArrayAsync();
            """);

        Assert.Multiple(() =>
        {
            Assert.That(run.Source, Is.Null);
            Assert.That(run.Diagnostics, Is.EqualTo(new[] { "FGQL018" }));
            Assert.That(run.Reported[0].GetMessage(), Does.Contain("'Where' is applied between the call and its terminal"));
            Assert.That(Underlined(run.Reported[0]), Is.EqualTo("Where"));
        });
    }

    /// <summary>
    /// A terminal given a predicate reads values the method does not take.
    /// </summary>
    /// <remarks>
    /// The predicate is a filter, and a filter's values have to be the method's parameters for the
    /// document to be written ahead of time. Put in the chain, it would be.
    /// </remarks>
    [Test]
    public void A_terminal_given_a_predicate_is_reported()
    {
        var run = Run("""
            [GraphQLQuery]
            private static IQueryable<Country> All()
                => GraphQLQueryable.For<Country>("countries");

            public static Task<Country> Run(string name) => All().FirstAsync(c => c.Name == name);
            """);

        Assert.Multiple(() =>
        {
            Assert.That(run.Source, Is.Null);
            Assert.That(run.Diagnostics, Is.EqualTo(new[] { "FGQL018" }));
            Assert.That(run.Reported[0].GetMessage(), Does.Contain("its terminal is given a predicate"));
            Assert.That(Underlined(run.Reported[0]), Is.EqualTo("c => c.Name == name"));
        });
    }

    /// <summary>A method group is the method reached without a call, which nothing can replace.</summary>
    [Test]
    public void A_compiled_method_used_as_a_value_is_reported()
    {
        var run = Run("""
            [GraphQLQuery]
            private static IQueryable<Country> All()
                => GraphQLQueryable.For<Country>("countries");

            public static Func<IQueryable<Country>> Run() => All;
            """);

        Assert.Multiple(() =>
        {
            Assert.That(run.Source, Is.Null);
            Assert.That(run.Diagnostics, Is.EqualTo(new[] { "FGQL018" }));
            Assert.That(run.Reported[0].GetMessage(), Does.Contain("it is used here as a value rather than called"));
        });
    }

    /// <summary>
    /// A result stored and run later is a terminal applied to a variable, not to the call.
    /// </summary>
    /// <remarks>
    /// The pair is recognised by its syntax — a terminal whose receiver is the call — because
    /// what a variable holds is not visible where the terminal is. So the call is the place to
    /// say it, and the terminal a line later is left alone.
    /// </remarks>
    [Test]
    public void A_compiled_methods_result_stored_for_later_is_reported()
    {
        var run = Run("""
            [GraphQLQuery]
            private static IQueryable<Country> All()
                => GraphQLQueryable.For<Country>("countries");

            public static Task<Country[]> Run()
            {
                var countries = All();
                return countries.ToArrayAsync();
            }
            """);

        Assert.Multiple(() =>
        {
            Assert.That(run.Source, Is.Null);
            Assert.That(run.Diagnostics, Is.EqualTo(new[] { "FGQL018" }));
            Assert.That(run.Reported[0].GetMessage(), Does.Contain("its result is used here without a terminal applied to it"));
            Assert.That(Underlined(run.Reported[0]), Is.EqualTo("All()"));
        });
    }

    // ---- where a compiled query is sent (FGQL020) ------------------------------------------

    /// <summary>
    /// An instance query is sent through the instance's own acceptor.
    /// </summary>
    /// <remarks>
    /// The shape a type with an injected client has. The call is made on an instance, so the
    /// replacement keeps that instance for the terminal, and the method added to the type reaches
    /// the acceptor through it.
    /// </remarks>
    [Test]
    public void An_instance_query_is_sent_through_its_instances_acceptor()
    {
        var run = Run("""
            [GraphQLQuery]
            private IQueryable<Country> All()
                => GraphQLQueryable.For<Country>("countries");

            public Task<Country[]> Run() => All().ToArrayAsync();
            """,
            type: "public partial class Snippet",
            acceptor: "[GraphQLQueryAcceptor] private readonly StringAcceptor _acceptor = new();");

        Assert.Multiple(() =>
        {
            Assert.That(run.Source, Does.Contain("__receiver"));
            Assert.That(run.Sender, Does.Contain("internal global::System.Threading.Tasks.ValueTask<TResult> __SendGraphQL<TResult>("));
            Assert.That(run.Sender, Does.Contain("=> _acceptor.SendGraphQLAsync(body, parse, cancellationToken);"));
            Assert.That(run.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// The method that sends a type's queries is added to the type, so the type has to be open to
    /// it.
    /// </summary>
    [Test]
    public void A_query_in_a_type_that_is_not_partial_has_nowhere_to_be_sent()
    {
        var run = Run(OneQuery, type: "public static class Snippet");

        Assert.Multiple(() =>
        {
            Assert.That(run.Source, Is.Null);
            Assert.That(run.Diagnostics, Is.EqualTo(new[] { "FGQL020" }));
            Assert.That(run.Reported[0].GetMessage(), Does.Contain("'Snippet' is not partial"));
        });
    }

    /// <summary>A type with no acceptor has said nothing about where its queries go.</summary>
    [Test]
    public void A_query_in_a_type_with_no_acceptor_has_nowhere_to_be_sent()
    {
        var run = Run(OneQuery, acceptor: "");

        Assert.Multiple(() =>
        {
            Assert.That(run.Source, Is.Null);
            Assert.That(run.Diagnostics, Is.EqualTo(new[] { "FGQL020" }));
            Assert.That(run.Reported[0].GetMessage(), Does.Contain("'Snippet' has no [GraphQLQueryAcceptor]"));
        });
    }

    /// <summary>
    /// Two acceptors are two answers to one question, and picking one would be a guess.
    /// </summary>
    /// <remarks>
    /// Reported at the second, which is the one that made the type ambiguous.
    /// </remarks>
    [Test]
    public void A_type_with_two_acceptors_has_no_one_place_to_send_to()
    {
        var run = Run(OneQuery, acceptor: """
            [GraphQLQueryAcceptor] private static StringAcceptor _first = new();

            [GraphQLQueryAcceptor] private static StringAcceptor _second = new();
            """);

        Assert.Multiple(() =>
        {
            Assert.That(run.Source, Is.Null);
            Assert.That(run.Diagnostics, Is.EqualTo(new[] { "FGQL020" }));
            Assert.That(run.Reported[0].GetMessage(), Does.Contain("marks more than one [GraphQLQueryAcceptor] (_first, _second)"));
            Assert.That(Underlined(run.Reported[0]), Is.EqualTo("_second"));
        });
    }

    /// <summary>A static query has no instance, so it cannot reach an acceptor that needs one.</summary>
    [Test]
    public void A_static_query_cannot_be_sent_through_an_instance_acceptor()
    {
        var run = Run(OneQuery,
            type: "public partial class Snippet",
            acceptor: "[GraphQLQueryAcceptor] private readonly StringAcceptor _acceptor = new();");

        Assert.Multiple(() =>
        {
            Assert.That(run.Source, Is.Null);
            Assert.That(run.Diagnostics, Is.EqualTo(new[] { "FGQL020" }));
            Assert.That(run.Reported[0].GetMessage(), Does.Contain("'All' is static and its acceptor '_acceptor' is not"));
        });
    }

    /// <summary>
    /// An acceptor whose type no provider connects to a transport is reported at the acceptor.
    /// </summary>
    /// <remarks>
    /// Left alone, it would be an error about a missing <c>SendGraphQLAsync</c> in a file the
    /// author did not write. The generator looks for the extension itself so that the error is
    /// about the member they did write, and says what would fix it.
    /// </remarks>
    [Test]
    public void An_acceptor_no_provider_connects_has_nowhere_to_send_to()
    {
        var run = Run(OneQuery, acceptor: "[GraphQLQueryAcceptor] private static Country _acceptor = new();");

        Assert.Multiple(() =>
        {
            Assert.That(run.Source, Is.Null);
            Assert.That(run.Diagnostics, Is.EqualTo(new[] { "FGQL020" }));
            Assert.That(run.Reported[0].GetMessage(), Does.Contain("nothing connects 'Country' to a transport"));
            Assert.That(Underlined(run.Reported[0]), Is.EqualTo("_acceptor"));
        });
    }

    /// <summary>A query and a call to it, for the cases about the type around them.</summary>
    private const string OneQuery = """
        [GraphQLQuery]
        private static IQueryable<Country> All()
            => GraphQLQueryable.For<Country>("countries");

        public static Task<Country[]> Run() => All().ToArrayAsync();
        """;

    /// <summary>The acceptor every type here has unless a case says otherwise.</summary>
    private const string Acceptor = "[GraphQLQueryAcceptor] private static StringAcceptor _acceptor = new();";

    /// <summary>
    /// What one run of the generators produced.
    /// </summary>
    /// <param name="Source">The compiled query's file, or null when nothing was compiled.</param>
    /// <param name="Sender">The method added to the type to send its queries, or null.</param>
    /// <param name="Declared">What the document generator wrote, or null when it ran and wrote nothing or did not run.</param>
    /// <param name="Diagnostics">What the generators and the analyzer reported, as IDs.</param>
    /// <param name="Reported">The same diagnostics, for a case that reads a message or a location.</param>
    private sealed record Result(string? Source, string? Sender, string? Declared, string[] Diagnostics, Diagnostic[] Reported);

    /// <summary>
    /// Compiles a type's members, runs the generators and the analyzer, and returns what came out.
    /// </summary>
    /// <param name="members">The members, calls included: interception is by location, so a query nobody calls produces nothing.</param>
    /// <param name="type">The type's declaration, for a case about the type.</param>
    /// <param name="acceptor">The member queries are sent through, for a case about the acceptor.</param>
    /// <param name="documents">Whether the document generator runs too.</param>
    private static Result Run(
        string members,
        string type = "public static partial class Snippet",
        string acceptor = Acceptor,
        bool documents = false)
    {
        string source = $$"""
            using System;
            using System.Linq;
            using System.Threading;
            using System.Threading.Tasks;
            using Feather.GraphQL;
            using Feather.GraphQL.Linq;
            using Feather.GraphQL.Linq.Query;
            using Feather.GraphQL.Linq.Analyzers.Tests;

            {{type}}
            {
                {{acceptor}}

                {{members}}
            }
            """;

        // The same opt-in the package ships, because what is generated is an interceptor and a
        // compilation without it rejects every one of them.
        var parse = new CSharpParseOptions(LanguageVersion.Preview)
            .WithFeatures([new KeyValuePair<string, string>(
                "InterceptorsNamespaces", "Feather.GraphQL.Linq.Generated")]);

        var compilation = CSharpCompilation.Create(
            "Called" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, parse)],
            SnippetReferences.All(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        // A partial method is unimplemented until the document generator has run, so that one
        // error is the only one a snippet may have before it.
        Assert.That(Errors(compilation).Where(e => !e.Contains("CS8795")), Is.Empty, "the snippet did not compile");

        ISourceGenerator[] generators = documents
            ? [new GraphQLQueryMethodGenerator().AsSourceGenerator(), new CompiledQueryGenerator().AsSourceGenerator()]
            : [new CompiledQueryGenerator().AsSourceGenerator()];

        CSharpGeneratorDriver
            .Create(generators, parseOptions: parse)
            .RunGeneratorsAndUpdateCompilation(compilation, out var compiled, out var generated);

        // What came out has to compile, which is the one thing reading the generated text cannot
        // tell. Asserted for every case rather than for the ones that think to ask.
        Assert.That(Errors(compiled), Is.Empty, "the generated code did not compile");

        var analyzed = compilation
            .WithAnalyzers([new CompilableQueryAnalyzer()])
            .GetAnalyzerDiagnosticsAsync()
            .GetAwaiter()
            .GetResult();

        var trees = compiled.SyntaxTrees.Skip(1)
            .Select(tree => (Path: Path.GetFileName(tree.FilePath), Text: tree.ToString()))
            .ToList();

        string? Find(Func<string, bool> path) => trees.Where(t => path(t.Path)).Select(t => t.Text).FirstOrDefault();

        Diagnostic[] reported = [.. generated, .. analyzed];

        return new Result(
            Find(p => p.StartsWith("GraphQLCompiledQuery", StringComparison.Ordinal)),
            Find(p => p.StartsWith("GraphQLAcceptor", StringComparison.Ordinal)),
            Find(p => !p.StartsWith("GraphQLCompiledQuery", StringComparison.Ordinal)
                && !p.StartsWith("GraphQLAcceptor", StringComparison.Ordinal)),
            [.. reported.Select(d => d.Id)],
            reported);
    }

    /// <summary>The source a diagnostic covers, which is what an editor draws a squiggle under.</summary>
    private static string Underlined(Diagnostic diagnostic)
        => diagnostic.Location.SourceTree is { } tree
            ? tree.GetText().ToString(diagnostic.Location.SourceSpan)
            : "";

    /// <summary>What a compilation rejects, as a message a failing case can read.</summary>
    private static string[] Errors(Compilation compilation)
        => [.. compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.ToString())];

    private static int Occurrences(string? text, string value)
    {
        int count = 0;

        for (int i = text?.IndexOf(value, StringComparison.Ordinal) ?? -1; i >= 0;
            i = text!.IndexOf(value, i + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
