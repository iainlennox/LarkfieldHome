using System.Text.Json;
using Larkfield.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Larkfield.Web.Services;

/// <summary>Where the outbox sends messages. The local version calls the handler; a deployed one would send to Azure Service Bus.</summary>
public interface IMessageSender { Task SendAsync(OutboxMessage message, CancellationToken cancellationToken); }

public class LocalMessageSender(StockCheckHandler handler) : IMessageSender
{
    public Task SendAsync(OutboxMessage message, CancellationToken cancellationToken) => message.Type switch
    {
        nameof(StockCheckRequested) => handler.HandleAsync(JsonSerializer.Deserialize<StockCheckRequested>(message.Body)!),
        _ => throw new InvalidOperationException($"No handler for {message.Type}")
    };
}

public class StockCheckHandler(OpsDb db)
{
    public async Task HandleAsync(StockCheckRequested message)
    {
        if (await db.Tasks.AnyAsync(t => t.Id == message.Id)) return;   // seen already

        db.Tasks.Add(new StockCheckTask
        {
            Id = message.Id,           // primary key, so a second copy can't be saved
            Warehouse = message.From,
            ItemNo = message.ItemNo,
            Quantity = message.Quantity
        });
        await db.SaveChangesAsync();
    }
}

public class OutboxDispatcher(IServiceScopeFactory scopes, TimeProvider clock, ILogger<OutboxDispatcher> logger) : BackgroundService
{
    public const int MaxAttempts = 10;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await DispatchAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "The outbox couldn't be read"); }
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        }
    }

    public async Task DispatchAsync(CancellationToken cancellationToken)
    {
        List<Guid> waiting;
        using (var scope = scopes.CreateScope())
            waiting = await scope.ServiceProvider.GetRequiredService<OpsDb>().Outbox
                .Where(m => m.SentAt == null && m.Attempts < MaxAttempts).OrderBy(m => m.CreatedAt).Select(m => m.Id).ToListAsync(cancellationToken);

        foreach (var id in waiting)
        {
            string? error = null;
            // Separate scopes, so a failed handler can't leave changes behind in the outbox's context
            using (var scope = scopes.CreateScope())
            {
                var message = await scope.ServiceProvider.GetRequiredService<OpsDb>().Outbox.AsNoTracking().SingleAsync(m => m.Id == id, cancellationToken);
                try { await scope.ServiceProvider.GetRequiredService<IMessageSender>().SendAsync(message, cancellationToken); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    error = ex.Message;
                    logger.LogWarning(ex, "Message {Id} failed on attempt {Attempt}", id, message.Attempts + 1);
                }
            }
            using (var scope = scopes.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<OpsDb>();
                var message = await db.Outbox.SingleAsync(m => m.Id == id, cancellationToken);
                message.Attempts++;
                message.LastError = error;
                if (error is null) message.SentAt = clock.GetUtcNow().UtcDateTime;
                await db.SaveChangesAsync(cancellationToken);
            }
        }
    }
}
