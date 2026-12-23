using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Otus.PaymentSystem.Payments.Application.Contracts;
using Otus.PaymentSystem.Payments.Application.Services;
using Otus.PaymentSystem.Payments.Domain.Aggregates;
using Otus.PaymentSystem.Payments.Host.IntegrationTests.Fakes;
using Otus.PaymentSystem.Payments.Infrastructure.Persistence;

namespace Otus.PaymentSystem.Payments.Host.IntegrationTests;

public class TransfersFlowIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task HappyPath_CreateTransfer_CompletesWithAuditOutboxAndWalletCalls()
    {
        using var factory = new PaymentsApiFactory();
        Guid fromUserId = Guid.NewGuid();
        Guid toUserId = Guid.NewGuid();
        using HttpClient client = factory.CreateClientFor(fromUserId);

        (HttpStatusCode status, string body) = await CreateTransferAsync(client, toUserId, 150m, "happy-1");
        Assert.Equal(HttpStatusCode.Accepted, status);
        Assert.Contains("\"status\":\"Created\"", body);
        Guid transferId = ReadTransferId(body);

        TransferView completed = await WaitForStatusAsync(client, transferId, "Completed");
        Assert.Null(completed.FailureCode);
        Assert.Equal(toUserId, completed.ToUserId);
        Assert.Equal(150m, completed.Amount);
        Assert.Equal("RUB", completed.Currency);
        Assert.NotNull(completed.CompletedAt);
        Assert.Equal(factory.Wallets.WalletId, completed.SourceWalletId);
        Assert.Equal(factory.Wallets.HoldIdFor(transferId), completed.HoldId);

        Assert.Equal(1, factory.Wallets.ListCalls);
        Assert.Equal(1, factory.Wallets.PlaceHoldCalls);
        Assert.Equal(1, factory.Wallets.ConfirmCalls);
        Assert.Equal(0, factory.Wallets.ReleaseCalls);
        Assert.Equal(1, factory.Fraud.CheckCalls);
        Assert.Equal(1, factory.Identity.CallsFor(toUserId));

        TransferSnapshot snapshot = await ReadSnapshotAsync(factory, transferId);
        Assert.NotNull(snapshot.Transfer);
        Assert.Equal(TransferStatus.Completed, snapshot.Transfer!.Status);
        Assert.Equal(
            new[]
            {
                "TransferCreated[none->Created]",
                "TransferHeld[Created->Held]",
                "TransferCompleted[Held->Completed]"
            },
            AuditPath(snapshot.Audit));
        Assert.Equal(
            new[] { "TransferCreated", "TransferCompleted" },
            snapshot.Outbox.Select(message => message.EventType).ToArray());
        Assert.Equal(
            new[] { "payment.transfer.created", "payment.transfer.completed" },
            snapshot.Outbox.Select(message => message.RoutingKey).ToArray());
        Assert.All(snapshot.Outbox, message =>
        {
            Assert.NotEqual(Guid.Empty, message.Id);
            Assert.Contains(message.Id.ToString(), message.Payload);
            Assert.Null(message.PublishedAt);
            Assert.Equal(0, message.Attempts);
        });
        IdempotencyRecord record = Assert.Single(snapshot.Idempotency);
        Assert.Equal(IdempotencyState.Completed, record.State);
        Assert.Equal(202, record.HttpStatus);

        // Повторная обработка уже завершённого перевода ничего не меняет.
        await ReprocessAsync(factory, transferId);
        Assert.Equal(1, factory.Wallets.PlaceHoldCalls);
        Assert.Equal(1, factory.Wallets.ConfirmCalls);
        Assert.Equal(0, factory.Wallets.ReleaseCalls);
        Assert.Equal(1, factory.Fraud.CheckCalls);
        TransferSnapshot afterReprocess = await ReadSnapshotAsync(factory, transferId);
        Assert.Equal(3, afterReprocess.Audit.Length);
        Assert.Equal(2, afterReprocess.Outbox.Length);
    }

    [Fact]
    public async Task InsufficientFunds_HoldRejected_TransferFailsWithWalletHoldRejected()
    {
        using var factory = new PaymentsApiFactory();
        factory.Wallets.HoldStatusCode = 409;
        factory.Wallets.HoldErrorCode = "InsufficientFunds";
        Guid fromUserId = Guid.NewGuid();
        using HttpClient client = factory.CreateClientFor(fromUserId);

        (HttpStatusCode status, string body) = await CreateTransferAsync(client, Guid.NewGuid(), 150m, "insufficient-1");
        Assert.Equal(HttpStatusCode.Accepted, status);
        Guid transferId = ReadTransferId(body);

        TransferView failed = await WaitForStatusAsync(client, transferId, "Failed");
        Assert.Equal("WalletHoldRejected", failed.FailureCode);
        Assert.NotNull(failed.FailureMessage);
        Assert.Null(failed.HoldId);

        Assert.Equal(1, factory.Wallets.ListCalls);
        Assert.Equal(1, factory.Wallets.PlaceHoldCalls);
        Assert.Equal(0, factory.Wallets.ConfirmCalls);
        Assert.Equal(0, factory.Wallets.ReleaseCalls);
        Assert.Equal(0, factory.Fraud.CheckCalls);

        TransferSnapshot snapshot = await ReadSnapshotAsync(factory, transferId);
        Assert.Equal(TransferStatus.Failed, snapshot.Transfer!.Status);
        Assert.Equal(
            new[] { "TransferCreated[none->Created]", "TransferFailed[Created->Failed]" },
            AuditPath(snapshot.Audit));
        Assert.Equal("WalletHoldRejected", snapshot.Audit[^1].FailureCode);
        Assert.Equal(
            new[] { "TransferCreated", "TransferFailed" },
            snapshot.Outbox.Select(message => message.EventType).ToArray());

        await ReprocessAsync(factory, transferId);
        Assert.Equal(1, factory.Wallets.PlaceHoldCalls);
        Assert.Equal(1, factory.Wallets.ListCalls);
        Assert.Equal(0, factory.Fraud.CheckCalls);
        TransferSnapshot afterReprocess = await ReadSnapshotAsync(factory, transferId);
        Assert.Equal(2, afterReprocess.Audit.Length);
        Assert.Equal(2, afterReprocess.Outbox.Length);
    }

    [Fact]
    public async Task FraudBlock_ReleasesHold_TransferFailsWithFraudBlocked()
    {
        using var factory = new PaymentsApiFactory();
        factory.Fraud.Mode = FraudMode.Block;
        Guid fromUserId = Guid.NewGuid();
        using HttpClient client = factory.CreateClientFor(fromUserId);

        (HttpStatusCode status, string body) = await CreateTransferAsync(client, Guid.NewGuid(), 150m, "fraud-block-1");
        Assert.Equal(HttpStatusCode.Accepted, status);
        Guid transferId = ReadTransferId(body);

        TransferView failed = await WaitForStatusAsync(client, transferId, "Failed");
        Assert.Equal("FraudBlocked", failed.FailureCode);
        Assert.Equal(factory.Wallets.HoldIdFor(transferId), failed.HoldId);

        Assert.Equal(1, factory.Wallets.PlaceHoldCalls);
        Assert.Equal(1, factory.Wallets.ReleaseCalls);
        Assert.Equal(0, factory.Wallets.ConfirmCalls);
        Assert.Equal(1, factory.Fraud.CheckCalls);
        Assert.Equal(new[] { factory.Wallets.HoldIdFor(transferId) }, factory.Wallets.ReleaseHoldIds);

        TransferSnapshot snapshot = await ReadSnapshotAsync(factory, transferId);
        Assert.Equal(TransferStatus.Failed, snapshot.Transfer!.Status);
        Assert.Equal(
            new[]
            {
                "TransferCreated[none->Created]",
                "TransferHeld[Created->Held]",
                "TransferFailed[Held->Failed]"
            },
            AuditPath(snapshot.Audit));
        Assert.Equal("FraudBlocked", snapshot.Audit[^1].FailureCode);
        Assert.Equal(
            new[] { "TransferCreated", "TransferFailed" },
            snapshot.Outbox.Select(message => message.EventType).ToArray());
    }

    [Fact]
    public async Task ConfirmFailure_MovesTransferToConfirming_AndReprocessIsNoOp()
    {
        using var factory = new PaymentsApiFactory();
        factory.Wallets.ConfirmStatusCode = 503;
        Guid fromUserId = Guid.NewGuid();
        using HttpClient client = factory.CreateClientFor(fromUserId);

        (HttpStatusCode status, string body) = await CreateTransferAsync(client, Guid.NewGuid(), 150m, "confirm-timeout-1");
        Assert.Equal(HttpStatusCode.Accepted, status);
        Guid transferId = ReadTransferId(body);

        TransferView confirming = await WaitForStatusAsync(client, transferId, "Confirming");
        Assert.Equal("WalletConfirmUnknown", confirming.FailureCode);
        Assert.Null(confirming.CompletedAt);
        Assert.Equal(1, factory.Wallets.PlaceHoldCalls);
        Assert.Equal(2, factory.Wallets.ConfirmCalls); // retry транзиентной ошибки
        Assert.Equal(0, factory.Wallets.ReleaseCalls);

        TransferSnapshot snapshot = await ReadSnapshotAsync(factory, transferId);
        Assert.Equal(TransferStatus.Confirming, snapshot.Transfer!.Status);
        Assert.Equal(
            new[]
            {
                "TransferCreated[none->Created]",
                "TransferHeld[Created->Held]",
                "TransferConfirming[Held->Confirming]"
            },
            AuditPath(snapshot.Audit));
        Assert.Equal("WalletConfirmUnknown", snapshot.Audit[^1].FailureCode);
        Assert.Equal(
            new[] { "TransferCreated" },
            snapshot.Outbox.Select(message => message.EventType).ToArray());

        using HttpResponseMessage listResponse = await client.GetAsync("/transfers?limit=10");
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        List<TransferView> list = JsonSerializer.Deserialize<List<TransferView>>(
            await listResponse.Content.ReadAsStringAsync(), JsonOptions)!;
        Assert.Contains(list, transfer => transfer.Id == transferId && transfer.Status == "Confirming");

        await ReprocessAsync(factory, transferId);
        Assert.Equal(2, factory.Wallets.ConfirmCalls);
        Assert.Equal(0, factory.Wallets.ReleaseCalls);
        TransferSnapshot afterReprocess = await ReadSnapshotAsync(factory, transferId);
        Assert.Equal(3, afterReprocess.Audit.Length);
        Assert.Single(afterReprocess.Outbox);
        Assert.Equal(TransferStatus.Confirming, afterReprocess.Transfer!.Status);
    }

    [Fact]
    public async Task ConfirmTransientFailure_RetriedAndSucceeds_TransferCompletes()
    {
        using var factory = new PaymentsApiFactory();
        factory.Wallets.FailConfirmTimes(1);
        Guid fromUserId = Guid.NewGuid();
        using HttpClient client = factory.CreateClientFor(fromUserId);

        (HttpStatusCode status, string body) = await CreateTransferAsync(client, Guid.NewGuid(), 150m, "confirm-retry-1");
        Assert.Equal(HttpStatusCode.Accepted, status);
        Guid transferId = ReadTransferId(body);

        TransferView completed = await WaitForStatusAsync(client, transferId, "Completed");
        Assert.Null(completed.FailureCode);
        Assert.Equal(2, factory.Wallets.ConfirmCalls);
        Assert.Equal(0, factory.Wallets.ReleaseCalls);

        TransferSnapshot snapshot = await ReadSnapshotAsync(factory, transferId);
        Assert.Equal(
            new[]
            {
                "TransferCreated[none->Created]",
                "TransferHeld[Created->Held]",
                "TransferCompleted[Held->Completed]"
            },
            AuditPath(snapshot.Audit));
        Assert.Equal(
            new[] { "TransferCreated", "TransferCompleted" },
            snapshot.Outbox.Select(message => message.EventType).ToArray());
    }

    [Fact]
    public async Task Idempotency_SameKeySamePayload_ReturnsSameTransferWithoutDuplicates()
    {
        using var factory = new PaymentsApiFactory();
        Guid fromUserId = Guid.NewGuid();
        Guid toUserId = Guid.NewGuid();
        using HttpClient client = factory.CreateClientFor(fromUserId);

        (HttpStatusCode firstStatus, string firstBody) = await CreateTransferAsync(client, toUserId, 100m, "idem-same");
        (HttpStatusCode secondStatus, string secondBody) = await CreateTransferAsync(client, toUserId, 100m, "idem-same");
        Assert.Equal(HttpStatusCode.Accepted, firstStatus);
        Assert.Equal(HttpStatusCode.Accepted, secondStatus);
        Assert.Equal(firstBody, secondBody);

        Guid transferId = ReadTransferId(firstBody);
        await WaitForStatusAsync(client, transferId, "Completed");

        Assert.Equal(1, await CountTransfersAsync(factory, fromUserId));
        Assert.Equal(1, factory.Wallets.PlaceHoldCalls);
        Assert.Equal(1, factory.Wallets.ConfirmCalls);
        TransferSnapshot snapshot = await ReadSnapshotAsync(factory, transferId);
        IdempotencyRecord record = Assert.Single(snapshot.Idempotency);
        Assert.Equal(IdempotencyState.Completed, record.State);
        Assert.Equal(202, record.HttpStatus);
        Assert.Equal(3, snapshot.Audit.Length);
        Assert.Equal(2, snapshot.Outbox.Length);
    }

    [Fact]
    public async Task Idempotency_SameKeyDifferentPayload_Returns409IdempotencyKeyReused()
    {
        using var factory = new PaymentsApiFactory();
        Guid fromUserId = Guid.NewGuid();
        Guid toUserId = Guid.NewGuid();
        using HttpClient client = factory.CreateClientFor(fromUserId);

        (HttpStatusCode firstStatus, string firstBody) = await CreateTransferAsync(client, toUserId, 100m, "idem-diff");
        Assert.Equal(HttpStatusCode.Accepted, firstStatus);
        Guid transferId = ReadTransferId(firstBody);

        (HttpStatusCode secondStatus, string secondBody) = await CreateTransferAsync(client, toUserId, 200m, "idem-diff");
        Assert.Equal(HttpStatusCode.Conflict, secondStatus);
        Assert.Equal("IdempotencyKeyReused", ReadCode(secondBody));

        await WaitForStatusAsync(client, transferId, "Completed");
        Assert.Equal(1, await CountTransfersAsync(factory, fromUserId));
        TransferSnapshot snapshot = await ReadSnapshotAsync(factory, transferId);
        IdempotencyRecord record = Assert.Single(snapshot.Idempotency);
        Assert.Equal(202, record.HttpStatus);
    }

    [Fact]
    public async Task InvalidTransfer_Returns400AndReplayReturnsSameFailure()
    {
        using var factory = new PaymentsApiFactory();
        Guid fromUserId = Guid.NewGuid();
        using HttpClient client = factory.CreateClientFor(fromUserId);

        (HttpStatusCode firstStatus, string firstBody) = await CreateTransferAsync(client, fromUserId, 50m, "invalid-self");
        Assert.Equal(HttpStatusCode.BadRequest, firstStatus);
        Assert.Equal("InvalidTransfer", ReadCode(firstBody));

        (HttpStatusCode replayStatus, string replayBody) = await CreateTransferAsync(client, fromUserId, 50m, "invalid-self");
        Assert.Equal(HttpStatusCode.BadRequest, replayStatus);
        Assert.Equal(firstBody, replayBody);

        Assert.Equal(0, await CountTransfersAsync(factory, fromUserId));
        Assert.Equal(0, factory.Identity.TotalCalls);
        Assert.Equal(0, factory.Wallets.ListCalls);
    }

    [Fact]
    public async Task IdempotencyKey_MissingOrTooLong_Returns400()
    {
        using var factory = new PaymentsApiFactory();
        Guid fromUserId = Guid.NewGuid();
        using HttpClient client = factory.CreateClientFor(fromUserId);

        (HttpStatusCode missingStatus, _) = await CreateTransferAsync(client, Guid.NewGuid(), 50m, idempotencyKey: null);
        Assert.Equal(HttpStatusCode.BadRequest, missingStatus);

        (HttpStatusCode tooLongStatus, _) = await CreateTransferAsync(client, Guid.NewGuid(), 50m, new string('k', 201));
        Assert.Equal(HttpStatusCode.BadRequest, tooLongStatus);

        Assert.Equal(0, await CountTransfersAsync(factory, fromUserId));
    }

    [Fact]
    public async Task RecipientNotFound_Returns404_AndResultIsReplayedAndCached()
    {
        using var factory = new PaymentsApiFactory();
        Guid fromUserId = Guid.NewGuid();
        Guid unknownRecipient = Guid.NewGuid();
        Guid blockedRecipient = Guid.NewGuid();
        factory.Identity.MarkUnknown(unknownRecipient);
        factory.Identity.MarkIneligible(blockedRecipient);
        using HttpClient client = factory.CreateClientFor(fromUserId);

        (HttpStatusCode firstStatus, string firstBody) = await CreateTransferAsync(client, unknownRecipient, 50m, "notfound-1");
        Assert.Equal(HttpStatusCode.NotFound, firstStatus);
        Assert.Equal("RecipientNotFound", ReadCode(firstBody));

        (HttpStatusCode replayStatus, string replayBody) = await CreateTransferAsync(client, unknownRecipient, 50m, "notfound-1");
        Assert.Equal(HttpStatusCode.NotFound, replayStatus);
        Assert.Equal(firstBody, replayBody);

        (HttpStatusCode secondKeyStatus, string secondKeyBody) = await CreateTransferAsync(client, unknownRecipient, 50m, "notfound-2");
        Assert.Equal(HttpStatusCode.NotFound, secondKeyStatus);
        Assert.Equal("RecipientNotFound", ReadCode(secondKeyBody));
        Assert.Equal(1, factory.Identity.CallsFor(unknownRecipient));

        (HttpStatusCode blockedStatus, string blockedBody) = await CreateTransferAsync(client, blockedRecipient, 50m, "notfound-blocked");
        Assert.Equal(HttpStatusCode.NotFound, blockedStatus);
        Assert.Equal("RecipientNotFound", ReadCode(blockedBody));
        Assert.Equal(1, factory.Identity.CallsFor(blockedRecipient));

        Assert.Equal(0, await CountTransfersAsync(factory, fromUserId));
        Assert.Equal(0, factory.Wallets.ListCalls);
    }

    [Fact]
    public async Task EligibilityServiceUnavailable_Returns503RecipientValidationUnavailable()
    {
        using var factory = new PaymentsApiFactory();
        factory.Identity.Unavailable = true;
        Guid fromUserId = Guid.NewGuid();
        Guid toUserId = Guid.NewGuid();
        using HttpClient client = factory.CreateClientFor(fromUserId);

        (HttpStatusCode status, string body) = await CreateTransferAsync(client, toUserId, 50m, "identity-down-1");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("RecipientValidationUnavailable", ReadCode(body));
        Assert.Equal(1, factory.Identity.CallsFor(toUserId));
        Assert.Equal(0, await CountTransfersAsync(factory, fromUserId));
    }

    [Fact]
    public async Task FraudUnavailable_BelowThreshold_Completes()
    {
        using var factory = new PaymentsApiFactory();
        factory.Fraud.Mode = FraudMode.Unavailable;
        factory.Fraud.FallbackThreshold = 900m;
        Guid fromUserId = Guid.NewGuid();
        using HttpClient client = factory.CreateClientFor(fromUserId);

        (HttpStatusCode status, string body) = await CreateTransferAsync(client, Guid.NewGuid(), 100m, "fraud-fallback-ok");
        Assert.Equal(HttpStatusCode.Accepted, status);
        Guid transferId = ReadTransferId(body);

        TransferView completed = await WaitForStatusAsync(client, transferId, "Completed");
        Assert.Null(completed.FailureCode);
        Assert.Equal(1, factory.Fraud.CheckCalls);
        Assert.Equal(1, factory.Fraud.SettingsCalls);
        Assert.Equal(1, factory.Wallets.PlaceHoldCalls);
        Assert.Equal(1, factory.Wallets.ConfirmCalls);
        Assert.Equal(0, factory.Wallets.ReleaseCalls);

        TransferSnapshot snapshot = await ReadSnapshotAsync(factory, transferId);
        Assert.Equal(
            new[]
            {
                "TransferCreated[none->Created]",
                "TransferHeld[Created->Held]",
                "TransferCompleted[Held->Completed]"
            },
            AuditPath(snapshot.Audit));
        Assert.Equal(
            new[] { "TransferCreated", "TransferCompleted" },
            snapshot.Outbox.Select(message => message.EventType).ToArray());
    }

    [Fact]
    public async Task FraudUnavailable_AtOrAboveThreshold_FailsWithFallbackBlocked()
    {
        using var factory = new PaymentsApiFactory();
        factory.Fraud.Mode = FraudMode.Unavailable;
        factory.Fraud.FallbackThreshold = 900m;
        Guid fromUserId = Guid.NewGuid();
        using HttpClient client = factory.CreateClientFor(fromUserId);

        (HttpStatusCode status, string body) = await CreateTransferAsync(client, Guid.NewGuid(), 900m, "fraud-fallback-block");
        Assert.Equal(HttpStatusCode.Accepted, status);
        Guid transferId = ReadTransferId(body);

        TransferView failed = await WaitForStatusAsync(client, transferId, "Failed");
        Assert.Equal("FallbackBlocked", failed.FailureCode);
        Assert.Equal(1, factory.Wallets.PlaceHoldCalls);
        Assert.Equal(1, factory.Wallets.ReleaseCalls);
        Assert.Equal(0, factory.Wallets.ConfirmCalls);

        TransferSnapshot snapshot = await ReadSnapshotAsync(factory, transferId);
        Assert.Equal(
            new[]
            {
                "TransferCreated[none->Created]",
                "TransferHeld[Created->Held]",
                "TransferFailed[Held->Failed]"
            },
            AuditPath(snapshot.Audit));
        Assert.Equal("FallbackBlocked", snapshot.Audit[^1].FailureCode);
        Assert.Equal(
            new[] { "TransferCreated", "TransferFailed" },
            snapshot.Outbox.Select(message => message.EventType).ToArray());
    }

    [Fact]
    public async Task History_ReturnsOwnTransfersNewestFirst_WithLimit_AndForeignTransferIsForbidden()
    {
        using var factory = new PaymentsApiFactory();
        Guid userA = Guid.NewGuid();
        Guid userB = Guid.NewGuid();
        Guid recipient = Guid.NewGuid();
        using HttpClient clientA = factory.CreateClientFor(userA);
        using HttpClient clientB = factory.CreateClientFor(userB);

        (_, string firstBody) = await CreateTransferAsync(clientA, recipient, 10m, "history-1");
        Guid firstId = ReadTransferId(firstBody);
        await WaitForStatusAsync(clientA, firstId, "Completed");
        await Task.Delay(20);

        (_, string secondBody) = await CreateTransferAsync(clientA, recipient, 20m, "history-2");
        Guid secondId = ReadTransferId(secondBody);
        await WaitForStatusAsync(clientA, secondId, "Completed");

        (_, string foreignBody) = await CreateTransferAsync(clientB, recipient, 30m, "history-b-1");
        Guid foreignId = ReadTransferId(foreignBody);
        await WaitForStatusAsync(clientB, foreignId, "Completed");

        using HttpResponseMessage limitedResponse = await clientA.GetAsync("/transfers?limit=1");
        Assert.Equal(HttpStatusCode.OK, limitedResponse.StatusCode);
        List<TransferView> limited = JsonSerializer.Deserialize<List<TransferView>>(
            await limitedResponse.Content.ReadAsStringAsync(), JsonOptions)!;
        TransferView only = Assert.Single(limited);
        Assert.Equal(secondId, only.Id);

        using HttpResponseMessage allResponse = await clientA.GetAsync("/transfers");
        Assert.Equal(HttpStatusCode.OK, allResponse.StatusCode);
        List<TransferView> all = JsonSerializer.Deserialize<List<TransferView>>(
            await allResponse.Content.ReadAsStringAsync(), JsonOptions)!;
        Assert.Equal(new[] { secondId, firstId }, all.Select(transfer => transfer.Id).ToArray());

        using HttpResponseMessage zeroResponse = await clientA.GetAsync("/transfers?limit=0");
        Assert.Equal(HttpStatusCode.OK, zeroResponse.StatusCode);
        List<TransferView> clamped = JsonSerializer.Deserialize<List<TransferView>>(
            await zeroResponse.Content.ReadAsStringAsync(), JsonOptions)!;
        Assert.Single(clamped);

        using HttpResponseMessage foreignResponse = await clientA.GetAsync($"/transfers/{foreignId}");
        Assert.Equal(HttpStatusCode.Forbidden, foreignResponse.StatusCode);

        using HttpResponseMessage missingResponse = await clientA.GetAsync($"/transfers/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);
    }

    [Fact]
    public async Task Unauthenticated_Requests_Return401()
    {
        using var factory = new PaymentsApiFactory();
        using HttpClient anonymous = factory.CreateClient();

        using HttpResponseMessage getResponse = await anonymous.GetAsync("/transfers");
        Assert.Equal(HttpStatusCode.Unauthorized, getResponse.StatusCode);

        using HttpResponseMessage postResponse = await anonymous.PostAsJsonAsync(
            "/transfers",
            new { toUserId = Guid.NewGuid(), amount = 10m, currency = "RUB" });
        Assert.Equal(HttpStatusCode.Unauthorized, postResponse.StatusCode);
    }

    private static async Task<(HttpStatusCode Status, string Body)> CreateTransferAsync(
        HttpClient client,
        Guid toUserId,
        decimal amount,
        string? idempotencyKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/transfers")
        {
            Content = JsonContent.Create(new { toUserId, amount, currency = "RUB" })
        };
        if (idempotencyKey is not null)
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);

        using HttpResponseMessage response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static Guid ReadTransferId(string body)
    {
        using JsonDocument document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("transferId").GetGuid();
    }

    private static string? ReadCode(string body)
    {
        using JsonDocument document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("code", out JsonElement code) ? code.GetString() : null;
    }

    private static async Task<TransferView> WaitForStatusAsync(HttpClient client, Guid transferId, string expectedStatus)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
        TransferView? last = null;
        while (DateTime.UtcNow < deadline)
        {
            using HttpResponseMessage response = await client.GetAsync($"/transfers/{transferId}");
            if (response.IsSuccessStatusCode)
            {
                last = JsonSerializer.Deserialize<TransferView>(
                    await response.Content.ReadAsStringAsync(), JsonOptions);
                if (last?.Status == expectedStatus)
                    return last;
            }

            await Task.Delay(50);
        }

        Assert.Fail($"Transfer {transferId} did not reach status {expectedStatus}; last status: {last?.Status ?? "<none>"}.");
        return last!;
    }

    private static async Task ReprocessAsync(PaymentsApiFactory factory, Guid transferId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        TransferOrchestrator orchestrator = scope.ServiceProvider.GetRequiredService<TransferOrchestrator>();
        await orchestrator.ProcessAsync(
            new TransferWorkItem(transferId, "test-token", Guid.NewGuid()),
            CancellationToken.None);
    }

    private static async Task<TransferSnapshot> ReadSnapshotAsync(PaymentsApiFactory factory, Guid transferId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        PaymentsDbContext db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        string id = transferId.ToString();

        Transfer? transfer = await db.Transfers.AsNoTracking().SingleOrDefaultAsync(item => item.Id == transferId);
        TransferAuditEntry[] audit = await db.TransferAudit.AsNoTracking()
            .Where(entry => entry.TransferId == transferId)
            .OrderBy(entry => entry.OccurredAt)
            .ToArrayAsync();
        OutboxMessage[] outbox = await db.Outbox.AsNoTracking()
            .Where(message => message.Payload.Contains(id))
            .OrderBy(message => message.OccurredAt)
            .ToArrayAsync();
        IdempotencyRecord[] idempotency = await db.IdempotencyKeys.AsNoTracking()
            .Where(record => record.TransferId == transferId)
            .ToArrayAsync();

        return new TransferSnapshot(transfer, audit, outbox, idempotency);
    }

    private static async Task<int> CountTransfersAsync(PaymentsApiFactory factory, Guid fromUserId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        PaymentsDbContext db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        return await db.Transfers.AsNoTracking().CountAsync(transfer => transfer.FromUserId == fromUserId);
    }

    private static string[] AuditPath(IEnumerable<TransferAuditEntry> audit) =>
        audit.Select(entry => $"{entry.EventType}[{entry.FromStatus ?? "none"}->{entry.ToStatus}]").ToArray();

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

    private sealed record TransferSnapshot(
        Transfer? Transfer,
        TransferAuditEntry[] Audit,
        OutboxMessage[] Outbox,
        IdempotencyRecord[] Idempotency);
}
