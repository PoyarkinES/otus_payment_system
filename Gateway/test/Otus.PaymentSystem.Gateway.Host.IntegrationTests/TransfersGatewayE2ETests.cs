using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace Otus.PaymentSystem.Gateway.Host.IntegrationTests;

/// <summary>
/// Сквозной сценарий через Gateway с настоящими JWT Identity:
/// регистрация → кошелёк → пополнение → перевод → история (/bff/transfers и /api/transfers).
/// </summary>
public sealed class TransfersGatewayE2ETests : IClassFixture<FullStackGatewayFactory>
{
    private const string Password = "Password1!";

    private readonly FullStackGatewayFactory _factory;

    public TransfersGatewayE2ETests(FullStackGatewayFactory factory) => _factory = factory;

    [Fact]
    public async Task RegisterTopUpTransferAndHistory_ThroughGateway_CompletesWithAuditOutboxAndBff()
    {
        using HttpClient anonymous = _factory.Gateway.CreateClient();

        (Guid senderId, string senderEmail, string senderToken) = await RegisterAndLoginAsync(anonymous, "sender");
        (Guid recipientId, _, string recipientToken) = await RegisterAndLoginAsync(anonymous, "recipient");

        using HttpClient sender = CreateAuthorizedClient(senderToken);

        // /bff/me читает данные из проверенного JWT
        using HttpResponseMessage me = await sender.GetAsync("/bff/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        using JsonDocument meJson = JsonDocument.Parse(await me.Content.ReadAsStringAsync());
        Assert.Equal(senderId, meJson.RootElement.GetProperty("userId").GetGuid());
        Assert.Equal(senderEmail, meJson.RootElement.GetProperty("email").GetString());

        // кошелёк отправителя и пополнение через Gateway
        using HttpResponseMessage walletResponse = await sender.PostAsJsonAsync("/api/wallets", new { currency = "RUB" });
        Assert.Equal(HttpStatusCode.Created, walletResponse.StatusCode);
        WalletView wallet = (await walletResponse.Content.ReadFromJsonAsync<WalletView>())!;
        Assert.Equal(senderId, wallet.UserId);

        using HttpResponseMessage deposit = await DepositAsync(sender, wallet.Id, 500m, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, deposit.StatusCode);
        Assert.Equal(500m, (await deposit.Content.ReadFromJsonAsync<WalletView>())!.Available);

        // перевод получателю: 202, затем воркер Payments доводит перевод до Completed
        string idempotencyKey = $"e2e-{Guid.NewGuid():D}";
        using HttpResponseMessage created = await CreateTransferAsync(sender, recipientId, 150m, idempotencyKey);
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        using JsonDocument createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        Guid transferId = createdJson.RootElement.GetProperty("transferId").GetGuid();
        Assert.Equal("Created", createdJson.RootElement.GetProperty("status").GetString());

        TransferView completed = await WaitForStatusAsync(sender, transferId, "Completed");
        Assert.Equal(senderId, completed.FromUserId);
        Assert.Equal(recipientId, completed.ToUserId);
        Assert.Equal(wallet.Id, completed.SourceWalletId);
        Assert.Equal(150m, completed.Amount);
        Assert.Equal("RUB", completed.Currency);
        Assert.Null(completed.FailureCode);
        Assert.NotNull(completed.CompletedAt);

        // повтор с тем же ключом идемпотентности возвращает тот же перевод и не создаёт дубль
        using HttpResponseMessage replay = await CreateTransferAsync(sender, recipientId, 150m, idempotencyKey);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        using JsonDocument replayJson = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
        Assert.Equal(transferId, replayJson.RootElement.GetProperty("transferId").GetGuid());

        // балансы: у отправителя списалось, у получателя зачислилось
        using HttpResponseMessage senderWalletResponse = await sender.GetAsync($"/api/wallets/{wallet.Id}");
        Assert.Equal(HttpStatusCode.OK, senderWalletResponse.StatusCode);
        WalletView senderAfter = (await senderWalletResponse.Content.ReadFromJsonAsync<WalletView>())!;
        Assert.Equal(350m, senderAfter.Available);
        Assert.Equal(0m, senderAfter.Held);
        Assert.Equal(350m, senderAfter.Total);

        using HttpClient recipient = CreateAuthorizedClient(recipientToken);
        using HttpResponseMessage recipientWalletsResponse = await recipient.GetAsync("/api/wallets");
        Assert.Equal(HttpStatusCode.OK, recipientWalletsResponse.StatusCode);
        WalletView[] recipientWallets = (await recipientWalletsResponse.Content.ReadFromJsonAsync<WalletView[]>())!;
        WalletView recipientWallet = Assert.Single(recipientWallets);
        Assert.Equal("RUB", recipientWallet.Currency);
        Assert.Equal(150m, recipientWallet.Available);

        // история через BFF и напрямую через прокси /api/transfers
        using HttpResponseMessage bffTransfersResponse = await sender.GetAsync("/bff/transfers?limit=10");
        Assert.Equal(HttpStatusCode.OK, bffTransfersResponse.StatusCode);
        BffTransfersView bffTransfers = (await bffTransfersResponse.Content.ReadFromJsonAsync<BffTransfersView>())!;
        BffTransferView bffTransfer = Assert.Single(bffTransfers.Transfers);
        Assert.Equal(transferId, bffTransfer.Id);
        Assert.Equal(senderId, bffTransfer.FromUserId);
        Assert.Equal(recipientId, bffTransfer.ToUserId);
        Assert.Equal(150m, bffTransfer.Amount);
        Assert.Equal("Completed", bffTransfer.Status);
        Assert.Null(bffTransfer.FailureCode);
        Assert.NotNull(bffTransfer.CompletedAt);

        using HttpResponseMessage directHistory = await sender.GetAsync("/api/transfers?limit=10");
        Assert.Equal(HttpStatusCode.OK, directHistory.StatusCode);
        TransferView[] history = (await directHistory.Content.ReadFromJsonAsync<TransferView[]>())!;
        Assert.Equal(transferId, Assert.Single(history).Id);

        // BFF-сводка кошельков видит итог перевода
        using HttpResponseMessage bffWalletsResponse = await sender.GetAsync("/bff/wallets?recentOperations=5");
        Assert.Equal(HttpStatusCode.OK, bffWalletsResponse.StatusCode);
        BffWalletsView bffWallets = (await bffWalletsResponse.Content.ReadFromJsonAsync<BffWalletsView>())!;
        BffWalletView bffWallet = Assert.Single(bffWallets.Wallets);
        Assert.Equal(wallet.Id, bffWallet.Id);
        Assert.Equal(350m, bffWallet.Available);
        Assert.Equal(350m, bffWallet.Total);
        Assert.Contains(bffWallets.Totals, total => total.Currency == "RUB" && total.Total == 350m);

        // audit и outbox в БД Payments
        await AssertAuditAndOutboxAsync(
            transferId,
            senderId,
            [
                "TransferCreated[none->Created]",
                "TransferHeld[Created->Held]",
                "TransferCompleted[Held->Completed]"
            ],
            "TransferCreated",
            "TransferCompleted");
    }

    [Fact]
    public async Task TransferWithInsufficientFunds_ThroughGateway_FailsAndKeepsBalance()
    {
        using HttpClient anonymous = _factory.Gateway.CreateClient();

        (Guid senderId, _, string senderToken) = await RegisterAndLoginAsync(anonymous, "poor-sender");
        (Guid recipientId, _, _) = await RegisterAndLoginAsync(anonymous, "poor-recipient");
        using HttpClient sender = CreateAuthorizedClient(senderToken);

        using HttpResponseMessage walletResponse = await sender.PostAsJsonAsync("/api/wallets", new { currency = "RUB" });
        Assert.Equal(HttpStatusCode.Created, walletResponse.StatusCode);
        WalletView wallet = (await walletResponse.Content.ReadFromJsonAsync<WalletView>())!;

        // кошелёк пустой: холд на 100 RUB отклоняется Wallets
        using HttpResponseMessage created = await CreateTransferAsync(
            sender,
            recipientId,
            100m,
            $"e2e-poor-{Guid.NewGuid():D}");
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        using JsonDocument createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        Guid transferId = createdJson.RootElement.GetProperty("transferId").GetGuid();

        TransferView failed = await WaitForStatusAsync(sender, transferId, "Failed");
        Assert.Equal("WalletHoldRejected", failed.FailureCode);
        Assert.NotNull(failed.FailureMessage);

        using HttpResponseMessage walletAfterResponse = await sender.GetAsync($"/api/wallets/{wallet.Id}");
        Assert.Equal(HttpStatusCode.OK, walletAfterResponse.StatusCode);
        WalletView walletAfter = (await walletAfterResponse.Content.ReadFromJsonAsync<WalletView>())!;
        Assert.Equal(0m, walletAfter.Available);
        Assert.Equal(0m, walletAfter.Held);
        Assert.Equal(0m, walletAfter.Total);

        using HttpResponseMessage historyResponse = await sender.GetAsync("/bff/transfers");
        Assert.Equal(HttpStatusCode.OK, historyResponse.StatusCode);
        BffTransfersView history = (await historyResponse.Content.ReadFromJsonAsync<BffTransfersView>())!;
        BffTransferView item = Assert.Single(history.Transfers);
        Assert.Equal(transferId, item.Id);
        Assert.Equal("Failed", item.Status);
        Assert.Equal("WalletHoldRejected", item.FailureCode);

        await AssertAuditAndOutboxAsync(
            transferId,
            senderId,
            [
                "TransferCreated[none->Created]",
                "TransferFailed[Created->Failed]"
            ],
            "TransferCreated",
            "TransferFailed");
    }

    [Fact]
    public async Task TransfersEndpoints_ThroughGateway_RequireAuthentication()
    {
        using HttpClient client = _factory.Gateway.CreateClient();

        using HttpResponseMessage list = await client.GetAsync("/api/transfers");
        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);

        using HttpResponseMessage create = await CreateTransferAsync(client, Guid.NewGuid(), 10m, "e2e-anonymous");
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);

        using HttpResponseMessage bff = await client.GetAsync("/bff/transfers");
        Assert.Equal(HttpStatusCode.Unauthorized, bff.StatusCode);
    }

    private static async Task<(Guid UserId, string Email, string AccessToken)> RegisterAndLoginAsync(
        HttpClient client,
        string prefix)
    {
        string email = $"{prefix}-{Guid.NewGuid():N}@otus.test";

        using HttpResponseMessage register = await client.PostAsJsonAsync(
            "/api/identity/auth/register",
            new { email, password = Password });
        string registerBody = await register.Content.ReadAsStringAsync();
        Assert.True(register.StatusCode == HttpStatusCode.Created, $"Регистрация вернула {(int)register.StatusCode}: {registerBody}");
        using JsonDocument registerJson = JsonDocument.Parse(registerBody);
        Guid userId = registerJson.RootElement.GetProperty("userId").GetGuid();

        using HttpResponseMessage login = await client.PostAsJsonAsync(
            "/api/identity/auth/login",
            new { email, password = Password });
        string loginBody = await login.Content.ReadAsStringAsync();
        Assert.True(login.StatusCode == HttpStatusCode.OK, $"Логин вернул {(int)login.StatusCode}: {loginBody}");
        using JsonDocument loginJson = JsonDocument.Parse(loginBody);
        string accessToken = loginJson.RootElement.GetProperty("accessToken").GetString()!;

        return (userId, email, accessToken);
    }

    private HttpClient CreateAuthorizedClient(string accessToken)
    {
        HttpClient client = _factory.Gateway.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    private static Task<HttpResponseMessage> DepositAsync(
        HttpClient client,
        Guid walletId,
        decimal amount,
        Guid idempotencyKey)
    {
        HttpRequestMessage request = new(HttpMethod.Post, $"/api/wallets/{walletId}/deposit")
        {
            Content = JsonContent.Create(new { amount })
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey.ToString("D"));
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> CreateTransferAsync(
        HttpClient client,
        Guid toUserId,
        decimal amount,
        string idempotencyKey)
    {
        HttpRequestMessage request = new(HttpMethod.Post, "/api/transfers")
        {
            Content = JsonContent.Create(new { toUserId, amount, currency = "RUB" })
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        return client.SendAsync(request);
    }

    private static async Task<TransferView> WaitForStatusAsync(
        HttpClient client,
        Guid transferId,
        string expectedStatus)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        TransferView? last = null;

        while (DateTimeOffset.UtcNow < deadline)
        {
            using HttpResponseMessage response = await client.GetAsync($"/api/transfers/{transferId}");
            if (response.StatusCode == HttpStatusCode.OK)
            {
                last = await response.Content.ReadFromJsonAsync<TransferView>();
                if (last?.Status == expectedStatus)
                    return last;
            }

            await Task.Delay(100);
        }

        Assert.Fail($"Перевод {transferId} не дошёл до статуса {expectedStatus}; последний статус: {last?.Status ?? "нет ответа"}.");
        return last!;
    }

    private async Task AssertAuditAndOutboxAsync(
        Guid transferId,
        Guid actorUserId,
        string[] expectedAudit,
        params string[] expectedOutboxEventTypes)
    {
        await using var connection = new NpgsqlConnection(_factory.PaymentsConnectionString);
        await connection.OpenAsync();

        await using (var auditCommand = new NpgsqlCommand(
            "SELECT \"EventType\", \"FromStatus\", \"ToStatus\", \"ActorUserId\" " +
            "FROM \"TransferAudit\" WHERE \"TransferId\" = @transferId ORDER BY \"OccurredAt\"",
            connection))
        {
            auditCommand.Parameters.AddWithValue("transferId", transferId);
            var entries = new List<string>();
            await using NpgsqlDataReader reader = await auditCommand.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                Assert.Equal(actorUserId, reader.GetGuid(3));
                string from = reader.IsDBNull(1) ? "none" : reader.GetString(1);
                entries.Add($"{reader.GetString(0)}[{from}->{reader.GetString(2)}]");
            }

            Assert.Equal(expectedAudit, entries);
        }

        await using (var outboxCommand = new NpgsqlCommand(
            "SELECT \"EventType\", \"RoutingKey\", \"PublishedAt\" " +
            "FROM \"Outbox\" WHERE \"Payload\" LIKE @pattern ORDER BY \"OccurredAt\"",
            connection))
        {
            outboxCommand.Parameters.AddWithValue("pattern", $"%{transferId}%");
            var eventTypes = new List<string>();
            var routingKeys = new List<string>();
            await using NpgsqlDataReader reader = await outboxCommand.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                eventTypes.Add(reader.GetString(0));
                routingKeys.Add(reader.GetString(1));
                // Публикатора outbox в Payments ещё нет: события лежат неопубликованными.
                Assert.True(reader.IsDBNull(2), "Outbox-сообщение неожиданно опубликовано.");
            }

            Assert.Equal(expectedOutboxEventTypes, eventTypes);
            Assert.Equal(expectedOutboxEventTypes.Length, routingKeys.Count);
            Assert.All(routingKeys, key => Assert.StartsWith("payment.transfer.", key));
        }
    }

    private sealed record WalletView(
        Guid Id,
        Guid UserId,
        string Currency,
        decimal Available,
        decimal Held,
        decimal Total,
        string Status);

    private sealed record TransferView(
        Guid Id,
        Guid FromUserId,
        Guid ToUserId,
        Guid? SourceWalletId,
        Guid? HoldId,
        decimal Amount,
        string Currency,
        string Status,
        string? FailureCode,
        string? FailureMessage,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        DateTimeOffset? CompletedAt);

    private sealed record BffTransfersView(IReadOnlyCollection<BffTransferView> Transfers);

    private sealed record BffTransferView(
        Guid Id,
        Guid FromUserId,
        Guid ToUserId,
        decimal Amount,
        string Currency,
        string Status,
        string? FailureCode,
        string? FailureMessage,
        DateTimeOffset CreatedAt,
        DateTimeOffset? CompletedAt);

    private sealed record BffWalletsView(
        IReadOnlyCollection<BffWalletView> Wallets,
        IReadOnlyCollection<BffTotalView> Totals);

    private sealed record BffWalletView(
        Guid Id,
        string Currency,
        decimal Available,
        decimal Held,
        decimal Total,
        string Status);

    private sealed record BffTotalView(
        string Currency,
        decimal Available,
        decimal Held,
        decimal Total);
}
