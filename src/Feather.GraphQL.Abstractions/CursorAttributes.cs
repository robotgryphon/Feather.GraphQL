using JetBrains.Annotations;

namespace Feather.GraphQL;

/// <summary>
/// Marks a <c>[GraphQLQuery]</c> parameter as the cursor to page forward from: the
/// <see cref="GraphQLPage{T}.EndCursor" /> of the page before. When it is set the query asks for
/// <c>first: n, after: cursor</c>; when it is null, for the first page.
/// </summary>
/// <remarks>
/// Only meaningful on a cursor-paged query (<c>PagingKind.Cursor</c>), and the parameter has to be
/// a <see cref="string" />. Pair it with <see cref="StartCursorAttribute" /> and one method pages
/// both ways: whichever cursor the caller passes decides the direction.
/// </remarks>
/// <example>
/// <code>
/// [GraphQLQuery]
/// private IQueryable&lt;Post&gt; Posts(int size, [EndCursor] string? after, [StartCursor] string? before)
///     =&gt; GraphQLQueryable.For&lt;Post&gt;("posts", o =&gt; o.Paging = PagingKind.Cursor).Take(size);
///
/// var first = await Posts(25, null, null).ToPageAsync();
/// var next = await Posts(25, first.EndCursor, null).ToPageAsync();
/// var back = await Posts(25, null, next.StartCursor).ToPageAsync();
/// </code>
/// </example>
[PublicAPI]
[AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
public sealed class EndCursorAttribute : Attribute;

/// <summary>
/// Marks a <c>[GraphQLQuery]</c> parameter as the cursor to page backward from: the
/// <see cref="GraphQLPage{T}.StartCursor" /> of the page after. When it is set the query asks for
/// <c>last: n, before: cursor</c>.
/// </summary>
/// <remarks>
/// Only meaningful on a cursor-paged query (<c>PagingKind.Cursor</c>), and the parameter has to be
/// a <see cref="string" />. See <see cref="EndCursorAttribute" /> for paging both ways.
/// </remarks>
[PublicAPI]
[AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
public sealed class StartCursorAttribute : Attribute;
