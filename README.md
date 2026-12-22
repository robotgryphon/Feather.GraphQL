# Feather.GraphQL

A GraphQL client for .NET where the query is decided at build time.

A LINQ chain is not translated when it runs — it is read by an analyzer while you compile, printed
into a GraphQL document, and the code that runs it is replaced by the request it stands for. There is no
expression tree at run time, no reflection, and nothing for NativeAOT to be unable to see.

A chain the compiler cannot translate is a **build error**. That is the design, not a limitation
being worked around: a query either compiles or it is not this library's to send.

---

## 1. Writing a query

A query is a method that returns the chain. The attribute marks it as one the compiler writes out,
and the caller applies the terminal:

```csharp
using Feather.GraphQL;
using Feather.GraphQL.Linq.Query;

// What the reply looks like. Ordinary classes — nothing to implement, nothing to register.
public class Country
{
    public string Name { get; set; } = "";
    public Continent Continent { get; set; } = new();
}

public class Continent
{
    public string Name { get; set; } = "";
}

// The server's filter input. Its shape is the schema's, not the element's — `continent` takes a
// string here, while the reply has an object.
public class CountryFilter
{
    public string? Continent { get; set; }
}

public partial class CountryQueries(HttpClient client)
{
    // Where this type's queries are sent.
    [GraphQLQueryAcceptor]
    private readonly HttpClient _client = client;

    // The query: its parameters are the only values it reads, and it ends without a terminal.
    [GraphQLQuery]
    private IQueryable<Country> InContinent(string code)
        => GraphQLQueryable.For<Country>("countries")
            .Where("filter", (CountryFilter f) => f.Continent == code)
            .Select(c => new Country
            {
                Name = c.Name,
                Continent = new Continent { Name = c.Continent.Name }
            });

    // Running it: a terminal applied straight to the call.
    public Task<Country[]> InContinentAsync(string code, CancellationToken cancellationToken = default)
        => InContinent(code).ToArrayAsync(cancellationToken);
}
```

The call and the terminal are replaced together, so the chain never runs. What goes on the wire is
fixed when you build:

```json
{"query":"query($code: String) { countries(filter: { continent: { eq: $code } }) { name continent { name } } }",
 "variables":{"code":"EU"}}
```

The predicate is in the document, not hidden inside a variable — see
[§2](#why-the-filter-is-in-the-document) for why, and how to turn it off.

One query, many terminals: `InContinent(code).FirstAsync()` asks for a page of one, and
`InContinent(code).CountAsync()` for the connection's `totalCount`. Each is compiled where it is
written.

To see the document without sending it, end the call with `ToGraphQLQuery()`. It is replaced by
the document `ToArrayAsync` would post, as a constant, and sends nothing — so a type that only
prints its queries needs no acceptor. A value the method is handed stays a variable in the document, named after its parameter:

```csharp
string document = InContinent(code).ToGraphQLQuery();
// query($code: String) { countries(filter: { continent: { eq: $code } }) { name continent { name } } }
```

### Building one query on another

A query method may start from a call to another, and add to it. Write the part every scenario
shares once, and let each scenario add its own filters, ordering, page and projection:

```csharp
[GraphQLQuery]
private IQueryable<Country> InContinent(string code)
    => GraphQLQueryable.For<Country>("countries")
        .Where("filter", (CountryFilter f) => f.Continent == code);

[GraphQLQuery]
private IQueryable<string> NamesInContinent(string code, int size)
    => InContinent(code).OrderBy(c => c.Name).Take(size).Select(c => c.Name);
```

`NamesInContinent(code, 10).ToArrayAsync()` is compiled into one document, as though the whole
chain had been written in `NamesInContinent`. The base is never called: its chain is read as the
start of this one, and a base may itself build on another.

What the base is handed has to be one of the calling method's parameters, which stays a variable
named after that parameter, or a constant, which is written into the document. Two things are
refused because the document could not say them: a `Where` or `OrderBy` after the base's `Take` or
`Skip` (the server filters before it pages, whatever order the chain wrote them in), and anything
but a `Take` or `Skip` after the base's `Select`. A base's `Select` that reads one of the base's
parameters needs it passed on under the same name, since the projection is copied as written.

### Adding to a query where it is called

The same operators — `Where`, `OrderBy`/`ThenBy`, `Take`, `Skip` and `Select` — may also be
written between a call and its terminal, reading the caller's own values:

```csharp
Country[] found = await InContinent(code)
    .Where(c => c.Name != skipped && c.Continent.Name != settings.Excluded)
    .Take(pageSize)
    .ToArrayAsync(cancellationToken);
```

That call compiles to a query of its own, its document printed at build time like any other, with
a variable for each value the call reads, named after what it was written as: `$skipped`,
`$settingsExcluded`, `$pageSize`. A name the method's parameters already use is numbered:
`$code2`.

**This form has a run-time cost the others do not.** `Queryable.Where` takes an
`Expression<Func<…>>`, and an interceptor has to keep its signature, so the C# compiler builds an
expression tree for each lambda every time the line runs — and the values the lambda captured are
read back out of it, by walking the tree and reading each field or property through reflection.
Nothing is interpreted or compiled, and it works under NativeAOT, but it allocates per call where a
query method allocates nothing. An argument the operator takes outright — `Take(pageSize)` — costs
nothing extra. On a hot path, prefer a query method that [builds on the
other](#building-one-query-on-another) and takes the values as parameters.

What a call-site lambda may read is narrower than what a method's can, because the value has to be
found in the expression tree again: a local, a parameter, a field or property read through one, a
member of the type, or a static. A computed value — `title.ToUpperInvariant()`, `DateTime.Now` —
is `FGQL015`; put it in a local first. A `Select` at the call may read the row, constants and
statics, but not the caller's locals, since it runs where the rows are read.

### Where a query is sent

The compiler writes a query's request and its reader, but not how it is sent. It hands both to the
member the declaring type marks `[GraphQLQueryAcceptor]`, through a `SendGraphQLAsync` extension
method that a provider declares for the member's type. `Feather.GraphQL.Linq.Providers.HttpClient`
is the provider for `HttpClient`: it posts to the client's `BaseAddress`, with whatever headers,
auth and retry the client was configured with.

The type has to be `partial`, since the compiler adds the method that reaches the acceptor, and it
holds one acceptor — a field or a property, private included. A static query needs a static
acceptor. A primary constructor's parameter cannot be marked, because another part of the type
cannot see it: assign it to a field, as above. Each of these is `FGQL020`, as is an acceptor whose
type no referenced provider connects.

---

## 2. How a query becomes a request

Everything above the dashed line happens while you compile. Nothing below it thinks about LINQ.

```mermaid
flowchart TD
    subgraph build["At build time — the analyzer"]
        direction TB
        SRC["Your [GraphQLQuery] method,<br/>and the terminal applied to its call"]
        READ["QueryChainReader<br/>walks the chain into ChainFacts"]
        DOC["QueryDocumentWriter<br/>prints the document, numbers the variables"]
        SEL["SelectionSetWriter<br/>selection set from the projection"]
        FIL["FilterSkeleton<br/>filter shape, values left as holes"]
        REPLY["ResponseStructWriter<br/>a struct per object in the reply,<br/>plus its reader"]
        BODY["BodyPlan<br/>constants merged into u8 literals"]
        EMIT["CompiledQueryGenerator<br/>emits the interceptors,<br/>and the method that reaches the acceptor"]

        SRC --> READ --> DOC
        READ --> FIL
        DOC --> SEL
        FIL --> DOC
        READ --> REPLY
        DOC --> BODY
        FIL --> BODY
        REPLY --> EMIT
        BODY --> EMIT
    end

    EMIT -.replaces the call and its terminal.-> CALL

    subgraph run["At run time — no LINQ anywhere"]
        direction TB
        CALL["Your call, and its terminal"]
        RENT["PooledBody.Rent"]
        WRITE["WriteRaw(constants)<br/>Write(your arguments)"]
        POST["acceptor.SendGraphQLAsync<br/>— the provider's: for HttpClient, a POST"]
        PARSE["the generated reader<br/>reads the reply into your types"]
        SHAPE["your Select lambda,<br/>re-emitted over the rows"]

        CALL --> RENT --> WRITE --> POST --> PARSE --> SHAPE
    end

    style build fill:#eef4ff,stroke:#5b7cbe
    style run fill:#eefaf0,stroke:#4f9d69
```

The method body never runs. Its chain exists so the compiler can read it and so the call
typechecks; the operators throw if they are ever reached, which happens only when a call was not
replaced. Nothing above the line knows what the acceptor is: the generated code calls
`SendGraphQLAsync` on it and binds to whichever provider declares one.

What the generator emits for the query above, roughly:

```csharp
using var body = PooledBody.Rent(128);

body.WriteRaw("{\"query\":\"query($code: String) { countries(filter: { continent: { eq: $code } }) "
            + "{ name continent { name } } }\",\"variables\":{\"code\":"u8);
body.Write(code);
body.WriteRaw("}}"u8);
```

The document is never escaped at run time, because it was escaped once when you built.

### Why the filter is in the document

The predicate is written out where the server can read it, with a variable for each value it
compares against — not handed over whole as `filter: $filter`. Both ask for the same rows, but only
one of them says so in the document: a cost or complexity analyser runs over the query before any
variable is coerced, so an opaque input object is one it has to assume the worst of. Written out,
the shape is the query's and only the values are late.

A value the compiler already knows is not a variable at all. `Where(b => b.Genre == "poetry")` is
`genre: { eq: "poetry" }` in the document, `b.InPrint` is `inPrint: { eq: true }`, and a `const`
is written as its value; only what the method was handed — `b.Title == title` — becomes `$title`. A
page size follows the same rule: `FirstOrDefaultAsync()` is `take: 1`, `Take(10)` is `take: 10`,
and only `Take(size)` is `take: $size`. A value known at build time gains nothing from being late,
and costs the analyser part of the question. Each call site still prints one document, whatever
its caller passes.

A variable is named after the parameter it carries, so `b.Title == title` declares `$title`, and
the `variables` object uses the same names. One parameter compared in two places is one variable.
A variable no parameter stands for is named after the argument it fills — `$order`, `$where`,
`$first` — and a name wanted twice is numbered from the second: `$order2`.

The cost is that a variable in a document has to declare its type, and what the schema calls a
comparison's value is inferred from the CLR type against HotChocolate's defaults — `string` is
`String`, `Guid` is `UUID`, `int` is `Int`. A type that could reasonably be called several things
is not guessed: `char`, `TimeSpan`, `Uri` and the unsigned integers leave the whole filter in one
variable of the filter input type, which needs no such name. Where the inference is wrong for your
schema — a field it types as `ID`, say, against a `string` here — turn it off for that query:

```csharp
GraphQLQueryable.For<Country>("countries", o => o.InlineFilter = false)
```

---

## 3. Supported LINQ methods

The chain starts at `GraphQLQueryable.For<T>(rootField)` in the method, and ends at the terminal its
caller applies to the call. Everything between is from this table; anything else is an error.

### Shaping the request

| Method                           | Effect on the document                                           | Notes                                                                                                       |
| -------------------------------- | ---------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------- |
| `Where(p => …)`                  | `where: …`, a filter input built  from the element's own fields | Comparisons on member paths, joined with `&&` and `\|\|`. A `bool` member alone is `eq: true`, negated `eq: false`. |
| `Where("arg", (TFilter f) => …)` | `arg: …`, a filter input of **your** shape                        | For when the schema's filter type is not the element's. The argument name is yours.                         |
| `Where("{ … }")`                 | `where: { … }`, exactly as you wrote it                          | For a filter LINQ cannot say. A constant, and the only `Where` in the chain. [More](#a-filter-linq-cannot-say). |
| `OrderBy` / `OrderByDescending`  | `order: $order` — `[{"field":"ASC"}]`                            | Keys and directions are known at build time, so the whole argument is a **constant**, not a variable value. |
| `ThenBy` / `ThenByDescending`    | appends to the same array                                        | Order of keys is the order you wrote them.                                                                  |
| `Select(c => …)`                 | **becomes the selection set**                                    | Only the fields you project are requested. The last `Select` wins.                                          |
| `Take(n)`                        | `take: n`, or `first: n` under cursor paging                     | A literal or a `const` is written into the document; only a value the method was handed binds a variable.   |
| `Skip(n)`                        | `skip: n`                                                        | Same rule. Not available under cursor paging — there is no offset to skip to.                               |

`||` becomes HotChocolate's `or:` list, and nests with `&&` as deeply as you write it, inside `Any`
and `All` included. Every value still gets a variable of its own:

```csharp
.Where(b => b.InPrint && (b.Title == term || b.Author.Name == term || b.Price < budget))
// where: { inPrint: { eq: true }, or: [{ title: { eq: $term } }, { author: { name: { eq: $term } } }, { price: { lt: $budget } }] }
```

`&&` needs no list until two conditions repeat an operation on one field, which one object cannot
hold; the repeat goes in `and:`. So `b.Title != a && b.Title != c` is
`{ title: { neq: $a }, and: [{ title: { neq: $c } }] }`. HotChocolate has neither list on the elements
of a list of numbers, dates, flags or enums, so `b.Scores.Any(s => s == 1 || s == 2)` is `FGQL015`.

#### A filter LINQ cannot say

When no predicate says it, write the filter yourself, as GraphQL. A `$name` in it is the method's
parameter of that name, and is sent as a variable like any other value:

```csharp
[GraphQLQuery]
private static IQueryable<Book> Search(string term)
    => GraphQLQueryable.For<Book>("books").Where("{ title: { contains: $term } }");
// query($term: String) { books(where: { title: { contains: $term } }) { … } }
```

`Where("filter", "{ … }")` names the argument too. The string has to be a constant, because it is part
of the document, and it is the whole filter: any other `Where` in the chain is `FGQL015`. The compiler
checks that its braces, brackets and strings close and that every `$name` is a parameter it can
declare. Field and operation names are yours to get right; the server is the first to read them.

### Ending the chain

| Terminal                               | Document                                                      | Returns                              |
| -------------------------------------- | ------------------------------------------------------------- | ------------------------------------ |
| `ToArrayAsync()`                       | the selection as written                                      | `T[]`                                |
| `ToListAsync()`                        | the selection as written                                      | `List<T>`                            |
| `FirstAsync` / `FirstOrDefaultAsync`   | adds `take: 1` — `first: 1` under cursor paging                | `T` / `T?`                           |
| `SingleAsync` / `SingleOrDefaultAsync` | adds `take: 2` — enough to prove there was not a second        | `T` / `T?`                           |
| `LastAsync` / `LastOrDefaultAsync`     | `last: 1`                                                     | `T` / `T?` — **cursor paging only**  |
| `AnyAsync`                             | asks for the cheapest scalar, page of 1                       | `bool`                               |
| `CountAsync` / `LongCountAsync`        | `totalCount` and **no rows at all**                           | `int` / `long` — needs a paged field |

The terminals' predicate overloads — `FirstAsync(c => …)` — are `FGQL018`: the predicate would read
values the method does not take. Put the `Where` in the method, over its parameters.

### How paging changes the shape

Set it where the chain starts — `GraphQLQueryable.For<T>("field", o => o.Paging = PagingKind.Cursor)`:

| `PagingKind`     | Rows arrive in   | `Take` binds | `Skip` | `Count` |
| ---------------- | ---------------- | ------------ | ------ | ------- |
| `None` (default) | the field itself | `take:`      | yes    | no      |
| `Cursor`         | `nodes { … }`    | `first:`     | no     | yes     |
| `Offset`         | `items { … }`    | `take:`      | yes    | yes     |

The generated reader is written for exactly one of these. It does not check which it got, because
the same compilation printed the document.

### Default argument names

`where`, `order`, `take`, `first`, `skip`, `last`. Change them per query with
`o => o.Arguments = new GraphQLArgumentNames { Filter = "filter" }`, or name one inline with the
`Where("arg", …)` overload.

---

## 4. Pitfalls

**A chain must be the body of a `[GraphQLQuery]` method returning it.** Written anywhere else it
has no call to replace — `FGQL017`. Composing a queryable into a local and filtering it later is
not supported; to share part of a chain, put it in a query method of its own and build on it —
see [Building one query on another](#building-one-query-on-another).

**The terminal goes on the call, in the same expression.** `ByCode(code).FirstAsync()` and
`ByCode(code).Take(5).FirstAsync()` are compiled; storing the call's result, returning it, passing
it on, putting an operator between the two that a query is not compiled from
(`ByCode(code).Distinct().FirstAsync()`), or taking the method as a delegate all reach the real
body — a queryable nothing can run. `FGQL018` catches each of these at build time, naming which.

**What you do with the answer is yours.** `(await ByCode(code).ToArrayAsync(token)).Roster()` is
ordinary code: the compiled part ends at the await, and the rest runs as you wrote it over the
rows that came back. A nested field the chain never asked for is unset there as anywhere else.

**There is no fallback.** A chain the compiler cannot translate used to run the slow way. It now
fails to build — `FGQL015`, naming the reason. The fix is to change the chain.

**Only settable properties are fields.** A computed property (`=> …`) or one with only a `get`
is not asked for and not read — it is the type's own business, as it is to System.Text.Json. Use a
`set` or `init` accessor for anything the server should fill.

**`Select` decides the selection set.** No `Select` means every scalar field of the element, which
is usually more than you want — `FGQL012` says so when a query has no `Where`, `Take` or `Select`
at all.

**Projections are re-emitted, not matched by name.** Your lambda runs over the rows verbatim, so a
rename or a computed value works. A nested object you pass through whole — `new Summary(c.Name,
c.Continent)` — is built as your declared type, not a mirror of it.

**A projection may end in your own code.** A nested `Select`, an extension method, anything that
runs client-side: the compiler traces the fields the call is handed rather than refusing the
query for a method it was never going to understand. `c.Continent.Countries.Select(n => n.Name)
.Joined()` asks for `continent { countries { name } }` and copies the call into the shaping, where
it runs over the rows that came back. A method handed the objects themselves gets their own
scalars filled in, since which of them it reads is not visible. What it may not be handed is the
row — `c.Describe()` on the element is `FGQL015`, because the row carries the element's fields
without being its type.

**A projection may mix the row with everything else.** A constant, a static of somebody else's, a
value the query method was handed, a lookup of your own indexed by a field: none of it reads a
row, so none of it asks the server for anything, and all of it is copied into the shaping where it
goes on meaning what it meant. `new Summary(Labels.Default, c.Name)` asks for `name` and nothing
besides. What a compiled query cannot reach is a local of the method (there is nowhere to declare
one — the body is a single expression) or a member private to the declaring type; both are
`FGQL015`, naming the value.

**A nested lambda may read the row it is nested in.** `c.Permissions.Select(p => p.Code + c.Name)`
asks for `permissions { code } name`: a projection nests, so more than one row is in scope, and a
read belongs to whichever one it starts at. The same goes for a sequence of your own filtered by a
field — `Known.Where(k => k == c.Code)` asks for `code` and leaves the list alone. What is refused
is a lambda over what a projection produced: in `.Select(n => new Row(n.Name)).Where(r => r.Title
!= "")`, `r.Title` is not a field of anything the server has, and `FGQL015` says so under `r`.

**`[JsonConverter]` makes a type a scalar.** A type your model hands to a converter — on the type
or on the member — arrives as one value, so it is asked for as one field: `[JsonConverter(typeof(
MoneyConverter))] class Money` under `c.Total` asks for `total`, not `total { amount currency }`.
The reader has always read such a member through its converter whatever the query said beneath it;
the document now agrees with it. Whether the converter writes a string, a number or an object
cannot be seen from here, so the model declaring one is taken at its word — if you want the
properties selected individually, do not put a converter over them.

**A path ends at a field that needs no selection set.** `c.Name.Length`, `c.Founded.Year`,
`c.Tags[0].Trim()`, `c.Total.Amount` — what is written after a scalar reads the value the server
sent, so it runs where the rows are and asks for nothing more. A path may equally run through an index or through a
client-side call that lands back on a row: `c.Permissions.First().Code` asks for
`permissions { code }`.

**A selected collection is held the way you declared it.** The reader accumulates a list as it
reads — the only shape that can be filled without knowing the count first — and then hands it to
the member. `List<T>` and the interfaces a list already is (`IEnumerable<T>`,
`IReadOnlyCollection<T>`, `IReadOnlyList<T>`, `ICollection<T>`, `IList<T>`) cost nothing at all:
the member *is* that list. `T[]` copies. Anything with a public constructor taking a collection —
`HashSet<T>`, `Collection<T>`, your own — is handed one; anything a collection expression builds,
`ImmutableArray<T>` and the rest of `System.Collections.Immutable` among them, gets `[.. rows]`.

Prefer `IReadOnlyCollection<T>`: it costs no conversion, and where a row is a generated mirror of
the payload the member is held as `IReadOnlyList<T>`, which is what a payload row should be. A
member declared as something mutable is held as that type instead, because your projection was
written against it and is copied verbatim.

A type none of those reach is `FGQL015`, naming the member and both ways out:

```
'Tags' is declared as 'Sack', and the reader has no way to make one: it reads the rows into a
read-only list, and nothing turns one of those into a 'Sack' — neither a public constructor
taking a collection nor a collection expression. Declare it 'IReadOnlyCollection<string>',
which the rows satisfy as they are, or give it a constructor taking 'IEnumerable<string>'
```

This is about members of the queried type, not about the terminal — `ToListAsync` still hands you
a `List<T>`.

**A refusal points at the part of the chain it is about.** `FGQL015` is reported against the
expression the compiler stopped at rather than against the method, so the squiggle lands under the
member, the call or the value that could not be translated, and the message names it. If a
projection is refused and it is not obvious why, the underlined expression is the answer.

**A nested object with no scalar fields cannot be selected on its own** — `FGQL014`. Say what to
take from it.

**Only `T[]` and `List<T>` come back as sequences.** There is no `IAsyncEnumerable` terminal;
streaming was removed rather than half-supported.

**`GroupBy`, `Join`, `SelectMany` and the rest of `IQueryable` are visible but not supported *in
the chain*.** A document asks the server for rows of one field; flattening, grouping or joining
them is a thing to do to rows, so the operator has no translation rather than a missing one. They
compile as far as the type system is concerned and then fail as `FGQL015`, naming the operator:

```
'SelectMany' is not one of the operators a query can be compiled from — a document asks the
server for rows, and reshaping them is something to do over the rows the query came back with,
inside the Select or after the await
```

Which is exactly where they do work. Inside the `Select` they are client-side code like any other,
and the fields they read are asked for where they land: over a queryable of hemispheres,
`h.Continents.SelectMany(c => c.Countries).Select(n => n.Name)` asks for
`continents { countries { name } }` — one path down, with `name` on the countries the selector
reached rather than on the continents it ran over. After the `await` they run over the rows that
came back: `(await …ToArrayAsync(token)).SelectMany(x => x).ToArray()`.

**The document is the path your projection walks, and nothing more.** If it walks back up to a
field it already had, so does the document: over a queryable of countries,
`c.Continent.Countries.Select(n => n.Name)` asks for `countries { continent { countries { name }
} }`, because that is what it reads — the continent of each country, and then that continent's
countries. It is a second trip through the resolvers, and the fix is to query what you actually
want: `GraphQLQueryable.For<Continent>("continents").Select(c => c.Countries.Select(n => n.Name))` asks
for `continents { countries { name } }`. Nothing collapses the round trip for you: a back-reference
resolving to the node you came from is a thing your schema may happen to do, not a thing GraphQL
promises, and your projection still reads through it.

A grouping's `Key` is not a field — it is the key selector's value, computed where the rows are —
so `GroupBy(n => n.Code).Select(g => g.Key)` asks for `code` and nothing else. What the grouping
holds is still rows, so `g.First().Name` asks for `name` too.

**There is no string path.** A document is compiled from a chain; there is no API for posting a string and deserializing whatever comes back. A model's own
`[JsonConverter]` is still honoured — the generated reader calls it with
`GraphQLJsonContextRegistry.Options` — and a converter that needs another type's contract finds it
in a context you register there yourself.

**Publishing with NativeAOT:** the analyzer targets `netstandard2.0` and opts out of AOT
properties, so a global `PublishAot=true` does not reach it. If you set `TargetFrameworks`
(plural) in your own build, note that the native compilation step does not run on a
multi-targeting outer build.

---

## Packages

| Package                                     | What it is                                                                                            | References                  |
| ------------------------------------------- | ----------------------------------------------------------------------------------------------------- | --------------------------- |
| `Feather.GraphQL.Abstractions`              | The declaring attributes — `[GraphQLQuery]`, `[GraphQLQueryAcceptor]`, the cursors — `PagingKind`, and the abstract `GraphQLException` | —                           |
| `Feather.GraphQL.Serialization`             | A reply's shape and how to read it: the error model, the reply parser delegate, `PooledBody`, the converter options | Abstractions                |
| `Feather.GraphQL.Http`                      | Posting a request body over `HttpClient` and reading the reply with a generated parser               | Abstractions, Serialization |
| `Feather.GraphQL.Linq`                      | The chain surface the compiler reads, and the analyzer that reads it. No translator, no transport     | Abstractions, Serialization |
| `Feather.GraphQL.Linq.Providers.HttpClient` | `SendGraphQLAsync` for `HttpClient`: what lets a client be a `[GraphQLQueryAcceptor]`                 | Linq, Http                  |

Install `Feather.GraphQL.Linq.Providers.HttpClient` and everything a compiled chain needs comes with
it. There is nothing to configure: the analyzer and the interceptor opt-in both ride in the
`Feather.GraphQL.Linq` package, the first under `analyzers/`, the second under `buildTransitive/`.

**The compile-time half is loaded by the compiler and by nothing else.** The LINQ package carries
`Feather.GraphQL.Linq.Compiler` (the chain generator) and `Feather.GraphQL.Linq.Analyzers` (the
diagnostics), both under `analyzers/dotnet/cs`.

**LINQ and HTTP meet in the provider, and only there.** Neither `Feather.GraphQL.Linq` nor the
code its analyzer writes knows how a query is sent: generated code calls `SendGraphQLAsync` on the
type's acceptor, in the `Feather.GraphQL` namespace, and the provider is what declares it for
`HttpClient`. So `Linq` takes no reference to `Http`, and a transport of your own is one extension
method — `SendGraphQLAsync<TResult>(this YourType, ReadOnlyMemory<byte> body,
GraphQLReplyParser<TResult> parse, CancellationToken)` — away. Generated code depends on
`Serialization` at run time, and on `Feather.GraphQL.Linq` for nothing at all.

## NativeAOT

Verified, not asserted. `samples/Feather.GraphQL.AotSmoke` publishes to a self-contained native
binary with zero trim or AOT warnings and exercises all three surfaces:

```bash
dotnet publish samples/Feather.GraphQL.AotSmoke -c Release -r osx-arm64 /p:PublishAot=true
```

That one runs against the projects in `src/`, which is not the same as running against the
packages. `samples/Feather.GraphQL.PackageSmoke` publishes the same program with one
`PackageReference` and no properties of its own, against packages `dotnet pack` has just written:

```bash
dotnet pack -c Release -o nupkg -p:Version=0.0.1-local
dotnet publish samples/Feather.GraphQL.PackageSmoke -c Release -r osx-arm64 \
  /p:PublishAot=true /p:FeatherVersion=0.0.1-local
```

It is deliberately outside the solution and stops the repository's `Directory.Build.props` at its
own folder, because what that file hands every project here is exactly what a consumer has to get
from the package instead.

## Benchmarks

The same query — `{ countries { name continent { name } } }` — sent over a canned
transport, so what is measured is the client and not a server or a network. Apple M5 Pro,
.NET 10.0.8 arm64, BenchmarkDotNet 0.15.8, 2026-09-13.

These numbers predate the removal of declared operations, which were measured alongside them, and
of the runtime string path, the old baseline. Rerun `ClientComparison` before quoting them.

**1 row**

| Method                              | Mean         | Allocated   |
| ----------------------------------- | ------------ | ----------- |
| **`[GraphQLQuery]` compiled chain** | **360.3 ns** | **1.60 KB** |
| `[GraphQLQuery]` chain, filtered    | 374.6 ns     | 1.60 KB     |
| GraphQL.Client                      | 953.0 ns     | 4.39 KB     |

**25 rows**

| Method                              | Mean           | Allocated   |
| ----------------------------------- | -------------- | ----------- |
| **`[GraphQLQuery]` compiled chain** | **2,630.7 ns** | **7.42 KB** |
| `[GraphQLQuery]` chain, filtered    | 2,660.8 ns     | 7.45 KB     |
| GraphQL.Client                      | 4,539.8 ns     | 9.65 KB     |

A compiled chain is roughly **1.7× faster than GraphQL.Client**. Carrying a variable costs nothing
measurable.

### What the numbers are and are not

**The comparison is narrow on purpose.** The transport is canned, so no row pays for a socket, a
server or a network — which is most of a real request. What is left is the part this library is
responsible for: building a request and reading a reply. Treat the ratios as the shape of the
difference, not as a speedup anyone will see end to end.

**The difference is build time.** Both Feather rows had their document escaped, their selection
set decided and their reader written when you built; a general-purpose client does each of those
per request. Allocation at 25 rows is close between the two Feather rows because the reply
dominates, and the reply is the same bytes either way.

**Timing moves under about 8% on generated rows are noise.** Editing the generator changes the
generated file's contents, which moves code and shifts alignment; unchanged code measures stable
to ~1% in a session, and rows whose source was regenerated do not. Judge generator changes on the
`Allocated` column, which is deterministic.

Raw tables are archived under [`docs/benchmarks/`](docs/benchmarks/), and
[`EndOfDayReport-2026-09-12.md`](EndOfDayReport-2026-09-12.md) records how the measurement
apparatus itself was tested, including the mistakes.

## Design notes

- [Eliminating the variable contract](docs/design/eliminating-the-variable-contract.md)
- [One compiled LINQ path](docs/design/one-compiled-linq-path.md)

## Specification

* [GraphQL Specification](https://spec.graphql.org/June2018/)
* [GraphQL homepage](https://graphql.org/learn)
