namespace Otus.PaymentSystem.Wallets.Infrastructure.Tests;

[CollectionDefinition("Wallets PostgreSQL", DisableParallelization = true)]
public sealed class WalletsPostgresTestGroup : ICollectionFixture<PostgresFixture>
{
}