using System.Linq.Expressions;
using MongoDB.Driver;

namespace CarParker.Data;

/// <summary>
/// Async counterparts for the MongoDB driver calls that only expose a blocking overload through
/// <see cref="IMongoCollection{TDocument}"/>. The blocking <c>Distinct</c> waits for a pooled
/// connection on the calling thread; under load that blocks thread-pool workers and makes Kestrel
/// stop accepting connections. These helpers keep the same query shape but acquire the connection
/// asynchronously.
/// </summary>
public static class MongoAsyncQueries
{
    public static async Task<List<TField>> DistinctListAsync<TDocument, TField>(
        this IMongoCollection<TDocument> collection,
        Expression<Func<TDocument, TField>> field,
        Expression<Func<TDocument, bool>> filter,
        CancellationToken cancellationToken = default
    )
    {
        using var cursor = await collection.DistinctAsync(
            field,
            filter,
            cancellationToken: cancellationToken
        );
        return await cursor.ToListAsync(cancellationToken);
    }
}
