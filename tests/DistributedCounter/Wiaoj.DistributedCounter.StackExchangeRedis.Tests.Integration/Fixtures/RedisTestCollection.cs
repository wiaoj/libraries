namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

[CollectionDefinition(Name)]
public sealed class RedisTestCollection : ICollectionFixture<RedisTestFixture> {
    public const string Name = "RedisTestCollection";
}