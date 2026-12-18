using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Otus.PaymentSystem.SharedKernel.Events;
using Otus.PaymentSystem.Wallets.Domain.Aggregates;
using System.Text.Json;

namespace Otus.PaymentSystem.Wallets.Infrastructure.Persistence.OutboxHandling
{
    /// <summary>
    /// outbox interceptor for saving domain events to the outbox table.
    /// </summary>
    public class OutboxSaveChangesInterceptor : SaveChangesInterceptor
    {
        private static readonly JsonSerializerOptions JsonOptions =
            new(JsonSerializerDefaults.Web);

        public OutboxSaveChangesInterceptor()
        {
        }

        /// <summary>
        /// save domain events to the outbox table before saving changes to the database.
        /// </summary>
        /// <param name="eventData"></param>
        /// <param name="result"></param>
        /// <returns></returns>
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            DbContext? context = eventData.Context;
            IEnumerable<EntityEntry<IHasDomainEvents>>? entries = context?.ChangeTracker.Entries<IHasDomainEvents>();
            var applicationEvents = entries?.SelectMany(e => e.Entity.DomainEvents.OfType<IApplicationEvent>()).ToList();

            foreach (IApplicationEvent applicationEvent in applicationEvents ?? Enumerable.Empty<IApplicationEvent>())
            {
                if (context == null || context.ChangeTracker.Entries<Domain.Aggregates.Outbox>()
                        .Any(a => a.Entity.Id == applicationEvent.EventId)) continue;

                var payload = JsonSerializer.Serialize(applicationEvent, applicationEvent.GetType(), JsonOptions);
                var outbox = Domain.Aggregates.Outbox.Create(applicationEvent, payload);
                context.Add(outbox);
            };

            return base.SavingChanges(eventData, result);
        }

        /// <summary>
        /// save domain events to the outbox table before saving changes to the database asynchronously.
        /// </summary>
        /// <param name="eventData"></param>
        /// <param name="result"></param>
        /// <param name="cancellationToken"></param>
        /// <returns></returns>
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            DbContext? context = eventData.Context;
            IEnumerable<EntityEntry<IHasDomainEvents>>? entries = context?.ChangeTracker.Entries<IHasDomainEvents>();
            var applicationEvents = entries?.SelectMany(e => e.Entity.DomainEvents.OfType<IApplicationEvent>()).ToList();

            foreach (IApplicationEvent applicationEvent in applicationEvents ?? Enumerable.Empty<IApplicationEvent>())
            {
                if (context == null || context.ChangeTracker.Entries<Domain.Aggregates.Outbox>()
                        .Any(a => a.Entity.Id == applicationEvent.EventId)) continue;

                var payload = JsonSerializer.Serialize(applicationEvent, applicationEvent.GetType(), JsonOptions);
                var outbox = Domain.Aggregates.Outbox.Create(applicationEvent, payload);
                context.Add(outbox);
            };

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }

        /// <summary>
        /// save domain events to the outbox table after saving changes to the database.
        /// </summary>
        /// <param name="eventData"></param>
        /// <param name="result"></param>
        /// <returns></returns>
        public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
        {
            if (eventData.Context is not { } context) return base.SavedChanges(eventData, result);
            foreach (EntityEntry<IHasDomainEvents> entry in context.ChangeTracker.Entries<IHasDomainEvents>())
            {
                entry.Entity.ClearDomainEvents();
            }

            return base.SavedChanges(eventData, result);
        }

        /// <summary>
        /// save domain events to the outbox table after saving changes to the database asynchronously.
        /// </summary>
        /// <param name="eventData"></param>
        /// <param name="result"></param>
        /// <param name="cancellationToken"></param>
        /// <returns></returns>
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is not { } context) return base.SavedChangesAsync(eventData, result, cancellationToken);
            foreach (EntityEntry<IHasDomainEvents> entry in context.ChangeTracker.Entries<IHasDomainEvents>())
            {
                entry.Entity.ClearDomainEvents();
            }

            return base.SavedChangesAsync(eventData, result, cancellationToken);
        }
    }
}