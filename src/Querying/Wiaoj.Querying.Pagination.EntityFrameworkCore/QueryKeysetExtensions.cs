using System.Buffers.Binary;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using Wiaoj.Pagination;
using Wiaoj.Pagination.Signing;
using Wiaoj.Preconditions;
using Wiaoj.Querying;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.EntityFrameworkCore;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Applies a query contract and returns one keyset page, seeking on the sort the caller chose.
/// </summary>
/// <remarks>
/// <para>
/// Applying a client-chosen sort and paging with a cursor fixed on another key computes the page window and the seek
/// window over different columns, and rows are skipped and repeated without an error (#73). The guard added for that
/// refuses the combination. This makes the two compose instead: the call knows the sort, so the cursor is built from
/// the sort keys followed by the tie-breaker, and the seek continues exactly where the ordering left off.
/// </para>
/// <para>
/// A cursor records which sort it was issued for. Sent back with a different <c>sort</c>, it would continue one
/// ordering in another — the same failure by a different route — so it is refused with a validation error.
/// </para>
/// </remarks>
public static class QueryKeysetExtensions {
    private const byte FormatVersion = 2;
    private const int NullKeyLength = -1;

    /// <summary>
    /// Validates and applies <paramref name="query"/> through <paramref name="schema"/>, projects each row to
    /// <typeparamref name="TResponse"/>, and returns the keyset page <paramref name="request"/> points at.
    /// </summary>
    /// <typeparam name="TEntity">The entity queried.</typeparam>
    /// <typeparam name="TResponse">The shape each row is returned in.</typeparam>
    /// <param name="source">The entity query, before any ordering.</param>
    /// <param name="query">The caller's filters, search and sort.</param>
    /// <param name="schema">The endpoint's query contract: projection, cursor keys and tie-breaker.</param>
    /// <param name="request">The cursor, limit and direction.</param>
    /// <param name="cancellationToken">A token to observe while waiting for the query.</param>
    /// <returns>The page, already in its response shape, with cursors for the pages either side.</returns>
    /// <exception cref="QueryValidationException">
    /// The query does not satisfy the schema; it sorts by a field not declared <c>AsCursor()</c>; or the cursor is
    /// unreadable or was issued for a different sort. All are the caller's to fix.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The schema cannot page with a cursor — no tie-breaker, no codec for it, a default sort field not declared
    /// <c>AsCursor()</c>.
    /// </exception>
    /// <remarks>
    /// The ordering is the caller's sort, or the schema's default sort, followed by the tie-breaker; with neither sort,
    /// the tie-breaker alone in ascending order. Null keys are sorted last regardless of direction.
    /// An ordering applied to <paramref name="source"/> before this call is replaced.
    /// </remarks>
    /// <example>
    /// <code>
    /// CursorResult&lt;AssetSummaryResponse&gt; page = await db.Assets
    ///     .Where(a =&gt; a.ApplicationId == appId)
    ///     .ToCursorResultAsync(query, schema, cursorRequest, ct);
    /// </code>
    /// </example>
    public static Task<CursorResult<TResponse>> ToCursorResultAsync<TEntity, TResponse>(
        this IQueryable<TEntity> source,
        QueryRequest query,
        QuerySchema<TEntity, TResponse> schema,
        CursorRequest request,
        CancellationToken cancellationToken = default) {

        return ToCursorResultCoreAsync(source, query, schema, request, signing: null, cancellationToken);
    }

    /// <summary>Returns a keyset page with authenticated cursors scoped to this endpoint.</summary>
    /// <typeparam name="TEntity">The entity queried.</typeparam>
    /// <typeparam name="TResponse">The shape each row is returned in.</typeparam>
    /// <param name="source">The authorized entity query, before any ordering.</param>
    /// <param name="query">The caller's filters, search and sort.</param>
    /// <param name="schema">The endpoint's query contract.</param>
    /// <param name="request">The cursor, limit and direction.</param>
    /// <param name="signing">The endpoint's signing and verification keys.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    /// <returns>The page and its signed cursors.</returns>
    /// <exception cref="QueryValidationException">The request or cursor is not valid, or the cursor was issued for a different sort.</exception>
    /// <remarks>Unsigned cursors are not accepted by this overload. Request the first page again when enabling signing.</remarks>
    public static Task<CursorResult<TResponse>> ToCursorResultAsync<TEntity, TResponse>(
        this IQueryable<TEntity> source,
        QueryRequest query,
        QuerySchema<TEntity, TResponse> schema,
        CursorRequest request,
        KeysetCursorSigning signing,
        CancellationToken cancellationToken) {

        Preca.ThrowIfNull(signing);
        return ToCursorResultCoreAsync(source, query, schema, request, signing, cancellationToken);
    }

    private static async Task<CursorResult<TResponse>> ToCursorResultCoreAsync<TEntity, TResponse>(
        IQueryable<TEntity> source,
        QueryRequest query,
        QuerySchema<TEntity, TResponse> schema,
        CursorRequest request,
        KeysetCursorSigning? signing,
        CancellationToken cancellationToken) {

        Preca.ThrowIfNull(source);
        Preca.ThrowIfNull(schema);

        schema.VerifyContract();
        IReadOnlyList<QueryCursorKey> keys = schema.ResolveCursorKeys(query.Sort);
        IQueryable<TEntity> filtered = source.ApplyValidatedQuery(query, schema);

        ParameterExpression entity = Expression.Parameter(typeof(TEntity), "e");
        Expression[] keyBodies = [.. keys.Select(key => Rebind(key.Selector, entity))];

        bool seeking = !request.Cursor.IsEmpty;
        bool forward = request.Direction == CursorDirection.Forward;
        ulong fingerprint = Fingerprint(keys);

        if(seeking) {
            object?[] pivot = ReadCursor(request.Cursor, fingerprint, keys, signing);
            filtered = filtered.Where(Expression.Lambda<Func<TEntity, bool>>(SeekPredicate(keys, keyBodies, pivot, forward), entity));
        }

        IQueryable<TEntity> ordered = Order(filtered, keys, keyBodies, entity, reverse: seeking && !forward);

        List<KeysetRow<TResponse>> rows = await ordered
            .Take(request.Limit + 1)
            .Select(RowProjection(schema.Projection, keyBodies, entity))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if(rows.Count == 0) {
            return CursorResult<TResponse>.Empty;
        }

        bool hasMore = rows.Count > request.Limit;
        if(hasMore) {
            rows.RemoveAt(rows.Count - 1);
        }

        if(seeking && !forward) {
            rows.Reverse();
        }

        // A hot-reloading deriver can rotate between requests; both cursors for one page use the same version.
        KeysetCursorSigning.PageSigner? pageSigner = signing?.BeginPage();
        CursorMetadata metadata = new(
            WriteCursor(rows[0].Keys, fingerprint, keys, pageSigner),
            WriteCursor(rows[^1].Keys, fingerprint, keys, pageSigner),
            hasPrevious: forward ? seeking : hasMore,
            hasNext: forward ? hasMore : seeking);

        return new CursorResult<TResponse>([.. rows.Select(row => row.Item)], metadata);
    }

    /// <summary>A projected row and the key values its cursor is written from, read in the same query.</summary>
    internal sealed class KeysetRow<TResponse> {
        public TResponse Item { get; set; } = default!;

        public object?[] Keys { get; set; } = [];
    }

    private static Expression<Func<TEntity, KeysetRow<TResponse>>> RowProjection<TEntity, TResponse>(
        Expression<Func<TEntity, TResponse>> projection,
        Expression[] keyBodies,
        ParameterExpression entity) {

        MemberInitExpression body = Expression.MemberInit(
            Expression.New(typeof(KeysetRow<TResponse>)),
            Expression.Bind(typeof(KeysetRow<TResponse>).GetProperty(nameof(KeysetRow<TResponse>.Item))!, Rebind(projection, entity)),
            Expression.Bind(typeof(KeysetRow<TResponse>).GetProperty(nameof(KeysetRow<TResponse>.Keys))!,
                Expression.NewArrayInit(typeof(object), keyBodies.Select(body => Expression.Convert(body, typeof(object))))));

        return Expression.Lambda<Func<TEntity, KeysetRow<TResponse>>>(body, entity);
    }

    private static IQueryable<TEntity> Order<TEntity>(
        IQueryable<TEntity> query,
        IReadOnlyList<QueryCursorKey> keys,
        Expression[] keyBodies,
        ParameterExpression entity,
        bool reverse) {

        Expression expression = query.Expression;
        bool first = true;
        for(int i = 0; i < keys.Count; i++) {
            Expression key = keyBodies[i];
            if(AllowsNull(key.Type)) {
                // false (non-null) before true (null) in the public order, regardless of the key direction.
                // Reverse both levels when seeking backwards so taking a window returns the nearest rows.
                expression = OrderLevel<TEntity>(expression, IsNull(key), entity, first, reverse);
                first = false;
            }

            expression = OrderLevel<TEntity>(expression, key, entity, first, keys[i].IsDescending != reverse);
            first = false;
        }

        return query.Provider.CreateQuery<TEntity>(expression);
    }

    private static Expression OrderLevel<TEntity>(Expression source, Expression key, ParameterExpression entity,
        bool first, bool descending) {
        string method = (first, descending) switch {
            (true, false) => nameof(Queryable.OrderBy),
            (true, true) => nameof(Queryable.OrderByDescending),
            (false, false) => nameof(Queryable.ThenBy),
            (false, true) => nameof(Queryable.ThenByDescending)
        };
        return Expression.Call(typeof(Queryable), method, [typeof(TEntity), key.Type], source,
            Expression.Quote(Expression.Lambda(key, entity)));
    }

    /// <summary>
    /// <c>(k0 ▷ p0) OR (k0 = p0 AND k1 ▷ p1) OR …</c>, where ▷ is the direction each key continues in.
    /// </summary>
    private static Expression SeekPredicate(IReadOnlyList<QueryCursorKey> keys, Expression[] keyBodies, object?[] pivot, bool forward) {
        Expression? predicate = null;
        Expression? equalSoFar = null;

        for(int i = 0; i < keys.Count; i++) {
            bool greaterThan = keys[i].IsDescending != forward;
            Expression step = SeekStep(keyBodies[i], pivot[i], greaterThan, forward);
            Expression term = equalSoFar is null ? step : Expression.AndAlso(equalSoFar, step);

            predicate = predicate is null ? term : Expression.OrElse(predicate, term);

            Expression equal = EqualTo(keyBodies[i], pivot[i]);
            equalSoFar = equalSoFar is null ? equal : Expression.AndAlso(equalSoFar, equal);
        }

        return predicate!;
    }

    private static Expression SeekStep(Expression key, object? pivot, bool greaterThan, bool forward) {
        if(pivot is null) {
            // A null pivot can only move into non-null keys in the reverse direction;
            // ties among nulls are handled by the following key in SeekPredicate.
            return forward ? Expression.Constant(false) : Expression.Not(IsNull(key));
        }

        if(!AllowsNull(key.Type)) {
            return Compare(key, pivot, greaterThan);
        }

        Expression isNull = IsNull(key);
        Expression compare = Compare(NonNullKey(key), pivot, greaterThan);
        return forward ? Expression.OrElse(isNull, compare) : Expression.AndAlso(Expression.Not(isNull), compare);
    }

    private static bool AllowsNull(Type type) => !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;

    private static Expression IsNull(Expression key) =>
        key.Type.IsValueType
            ? Expression.Not(Expression.Property(key, nameof(Nullable<int>.HasValue)))
            : Expression.ReferenceEqual(key, Expression.Constant(null, key.Type));

    // A boxed Nullable<T> with a value is a boxed T, so build the comparison on the non-null member.
    private static Expression NonNullKey(Expression key) =>
        Nullable.GetUnderlyingType(key.Type) is not null ? Expression.Property(key, nameof(Nullable<int>.Value)) : key;

    private static MethodCallExpression CursorParameter(Type type, object value) =>
        Expression.Call(typeof(EF), nameof(EF.Parameter), [type], Expression.Constant(value, type));

    /// <summary>
    /// <c>key &gt; pivot</c> or <c>key &lt; pivot</c>, in the form each type translates correctly.
    /// </summary>
    /// <remarks>
    /// The same rules as the composite seeks in <c>Wiaoj.Pagination.EntityFrameworkCore</c>. <see cref="string"/> goes
    /// through <see cref="string.Compare(string, string)"/>; a type declaring relational operators uses them, since a
    /// provider may translate the operator form specially (SQLite compares <see cref="decimal"/> text through a function
    /// for it, but not for <c>CompareTo</c>); an enum compares as its underlying number; anything else goes through
    /// <see cref="IComparable{T}.CompareTo"/>, which EF Core reduces to a column comparison for value-converted keys.
    /// </remarks>
    private static Expression Compare(Expression key, object value, bool greaterThan) {
        Type type = key.Type;

        if(type == typeof(string)) {
            MethodInfo compare = typeof(string).GetMethod(nameof(string.Compare), [typeof(string), typeof(string)])!;
            return Relational(Expression.Call(compare, key, CursorParameter(type, value)), Expression.Constant(0), greaterThan);
        }

        if(type.IsEnum) {
            Type underlying = Enum.GetUnderlyingType(type);
            return Relational(Expression.Convert(key, underlying), CursorParameter(underlying, Convert.ChangeType(value, underlying, System.Globalization.CultureInfo.InvariantCulture)), greaterThan);
        }

        if(type == typeof(bool)) {
            // false < true; expression trees do not define relational operators on Boolean.
            Expression parameter = CursorParameter(type, value);
            return greaterThan
                ? Expression.AndAlso(key, Expression.Not(parameter))
                : Expression.AndAlso(Expression.Not(key), parameter);
        }

        if(type.IsPrimitive || DeclaresOperator(type, greaterThan ? "op_GreaterThan" : "op_LessThan")) {
            return Relational(key, CursorParameter(type, value), greaterThan);
        }

        return Relational(CompareTo(key, value), Expression.Constant(0), greaterThan);
    }

    private static Expression EqualTo(Expression key, object? value) {
        if(value is null) {
            return IsNull(key);
        }

        Type type = key.Type;
        if(Nullable.GetUnderlyingType(type) is not null) {
            return Expression.AndAlso(Expression.Not(IsNull(key)), EqualTo(NonNullKey(key), value));
        }

        if(type.IsEnum) {
            Type underlying = Enum.GetUnderlyingType(type);
            return Expression.Equal(Expression.Convert(key, underlying), CursorParameter(underlying, Convert.ChangeType(value, underlying, System.Globalization.CultureInfo.InvariantCulture)));
        }

        if(type.IsPrimitive || type == typeof(string) || DeclaresOperator(type, "op_Equality")) {
            return Expression.Equal(key, CursorParameter(type, value));
        }

        Expression equal = Expression.Equal(CompareTo(key, value), Expression.Constant(0));
        return type.IsValueType ? equal : Expression.AndAlso(Expression.Not(IsNull(key)), equal);
    }

    private static MethodCallExpression CompareTo(Expression key, object value) {
        Type comparable = typeof(IComparable<>).MakeGenericType(key.Type);

        if(!comparable.IsAssignableFrom(key.Type)) {
            throw new InvalidOperationException(
                $"The cursor key {key} is a {key.Type.Name}, which declares no relational operators and does not implement " +
                $"IComparable<{key.Type.Name}>, so a seek cannot compare it.");
        }

        return Expression.Call(key, comparable.GetMethod(nameof(IComparable<object>.CompareTo))!, CursorParameter(key.Type, value));
    }

    private static BinaryExpression Relational(Expression left, Expression right, bool greaterThan) {
        return greaterThan ? Expression.GreaterThan(left, right) : Expression.LessThan(left, right);
    }

    private static bool DeclaresOperator(Type type, string name) {
        return type.GetMethod(name, BindingFlags.Public | BindingFlags.Static, [type, type]) is not null;
    }

    private static Expression Rebind(LambdaExpression lambda, ParameterExpression parameter) {
        return new ParameterRebinder(lambda.Parameters[0], parameter).Visit(lambda.Body);
    }

    private sealed class ParameterRebinder(ParameterExpression from, ParameterExpression to) : ExpressionVisitor {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }

    /// <summary>
    /// Identifies the ordering a cursor belongs to: each key's name and direction, in order.
    /// </summary>
    /// <remarks>FNV-1a over the description. It detects a changed sort; it is not a signature against tampering.</remarks>
    private static ulong Fingerprint(IReadOnlyList<QueryCursorKey> keys) {
        string description = string.Join('|', keys.Select(key => $"{key.Name}:{(key.IsDescending ? 'd' : 'a')}"));

        ulong hash = 14695981039346656037UL;
        foreach(byte b in Encoding.UTF8.GetBytes(description)) {
            hash = (hash ^ b) * 1099511628211UL;
        }

        return hash;
    }

    /// <summary>Version, fingerprint, key count, then each key as length-prefixed UTF-8 or a null marker.</summary>
    private static CursorToken WriteCursor(object?[] values, ulong fingerprint, IReadOnlyList<QueryCursorKey> keys,
        KeysetCursorSigning.PageSigner? signer) {
        byte[]?[] encoded = new byte[keys.Count][];
        for(int i = 0; i < keys.Count; i++) {
            encoded[i] = values[i] is { } value ? Encoding.UTF8.GetBytes(keys[i].Codec.Encode(value)) : null;
        }

        byte[] buffer = new byte[1 + sizeof(ulong) + 1 + encoded.Sum(bytes => sizeof(int) + (bytes?.Length ?? 0))];
        buffer[0] = FormatVersion;
        BinaryPrimitives.WriteUInt64BigEndian(buffer.AsSpan(1), fingerprint);
        buffer[1 + sizeof(ulong)] = (byte)keys.Count;

        int offset = 1 + sizeof(ulong) + 1;
        foreach(byte[]? bytes in encoded) {
            BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(offset), bytes?.Length ?? NullKeyLength);
            offset += sizeof(int);
            if(bytes is not null) {
                bytes.CopyTo(buffer, offset);
                offset += bytes.Length;
            }
        }

        return signer is { } pageSigner ? pageSigner.Sign(buffer) : CursorToken.FromBytes(buffer);
    }

    private static object?[] ReadCursor(CursorToken token, ulong fingerprint, IReadOnlyList<QueryCursorKey> keys, KeysetCursorSigning? signing) {
        byte[] buffer;
        if(signing is null) {
            try {
                buffer = token.ToBytes();
            }
            catch(FormatException) {
                throw CursorError(QueryValidationErrorCode.InvalidCursor, "The cursor is not a valid cursor.");
            }
        }
        else if(!signing.TryVerify(token, out buffer)) {
            throw CursorError(QueryValidationErrorCode.InvalidCursor,
                "The cursor is not valid for this endpoint; request the first page again without a cursor.");
        }

        const int header = 1 + sizeof(ulong) + 1;
        if(buffer.Length < header) {
            throw CursorError(QueryValidationErrorCode.InvalidCursor, "The cursor is not a valid cursor.");
        }

        if(buffer[0] != FormatVersion) {
            throw CursorError(QueryValidationErrorCode.InvalidCursor,
                "This cursor format is no longer supported; request the first page again without a cursor.");
        }

        if(BinaryPrimitives.ReadUInt64BigEndian(buffer.AsSpan(1)) != fingerprint || buffer[1 + sizeof(ulong)] != keys.Count) {
            throw CursorError(QueryValidationErrorCode.CursorSortChanged,
                "The cursor was issued for a different sort. Continuing it under this sort would skip and repeat rows; " +
                "request the first page again without a cursor.");
        }

        object?[] values = new object?[keys.Count];
        int offset = header;
        for(int i = 0; i < keys.Count; i++) {
            if(buffer.Length - offset < sizeof(int)) {
                throw CursorError(QueryValidationErrorCode.InvalidCursor, "The cursor is not a valid cursor.");
            }

            int length = BinaryPrimitives.ReadInt32BigEndian(buffer.AsSpan(offset));
            offset += sizeof(int);

            if(length == NullKeyLength && AllowsNull(keys[i].Selector.ReturnType)) {
                continue;
            }

            if(length < 0 || length > buffer.Length - offset) {
                throw CursorError(QueryValidationErrorCode.InvalidCursor, "The cursor is not a valid cursor.");
            }

            try {
                values[i] = keys[i].Codec.Decode(Encoding.UTF8.GetString(buffer, offset, length));
            }
            catch(FormatException) {
                throw CursorError(QueryValidationErrorCode.InvalidCursor, "The cursor is not a valid cursor.");
            }

            offset += length;
        }

        if(offset != buffer.Length) {
            throw CursorError(QueryValidationErrorCode.InvalidCursor, "The cursor is not a valid cursor.");
        }

        return values;
    }

    private static QueryValidationException CursorError(QueryValidationErrorCode code, string message) {
        return new QueryValidationException(new QueryValidationResult([new QueryValidationError(PaginationParameters.Cursor, code, message)]));
    }
}
