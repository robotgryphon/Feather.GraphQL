using JetBrains.Annotations;

namespace Feather.GraphQL;

/// <summary>
/// One page of a cursor-paged connection: its rows and the cursors either side of them.
/// </summary>
/// <remarks>
/// What <c>ToPageAsync()</c> returns, read from the connection's <c>nodes</c> and <c>pageInfo</c>
/// in the same reply. Pass <see cref="EndCursor" /> back as an <see cref="EndCursorAttribute" />
/// parameter for the next page, or <see cref="StartCursor" /> as a
/// <see cref="StartCursorAttribute" /> parameter for the previous one.
/// </remarks>
/// <param name="Items">The rows on this page.</param>
/// <param name="StartCursor">The cursor of the first row, or null for an empty page.</param>
/// <param name="EndCursor">The cursor of the last row, or null for an empty page.</param>
/// <param name="HasNextPage">Whether there are rows after this page.</param>
/// <param name="HasPreviousPage">Whether there are rows before this page.</param>
[PublicAPI]
public sealed record GraphQLPage<T>(
    IReadOnlyList<T> Items,
    string? StartCursor,
    string? EndCursor,
    bool HasNextPage,
    bool HasPreviousPage);
