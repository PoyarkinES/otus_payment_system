using Microsoft.EntityFrameworkCore;
using Npgsql;
using Otus.PaymentSystem.Payments.Infrastructure.Persistence;

namespace Otus.PaymentSystem.Payments.Infrastructure.Tests;

public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly string _connectionString;

    public PostgresFixture()
    {
        _connectionString = Environment.GetEnvironmentVariable("PAYMENTS_TEST_DB")
            ?? throw new InvalidOperationException(
                "Задайте PAYMENTS_TEST_DB (Host=localhost;Port=5434;Database=otus_payments_test;Username=postgres;Password=...).");

        var database = new NpgsqlConnectionStringBuilder(_connectionString).Database;
        if (string.IsNullOrWhiteSpace(database) ||
            !database.Contains("test", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"PAYMENTS_TEST_DB должен указывать на тестовую базу, а не на '{database}'.");
        }
    }

    public string ConnectionString => _connectionString;

    public async Task InitializeAsync()
    {
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(_connectionString)
            .Options;

        await using var db = new PaymentsDbContext(options);
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;
}

[CollectionDefinition("Payments PostgreSQL", DisableParallelization = true)]
public sealed class PaymentsPostgresTestGroup : ICollectionFixture<PostgresFixture>
{
}
