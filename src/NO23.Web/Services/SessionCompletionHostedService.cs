namespace NO23.Web.Services;

/// <summary>Ders süresi dolduğunda planlanmış kayıtları tamamlandıya çevirir.
/// İptal, gelmedi ve ertelendi gibi manuel durumlara dokunmaz.</summary>
public sealed class SessionCompletionHostedService(IServiceScopeFactory scopeFactory, ILogger<SessionCompletionHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                await scope.ServiceProvider.GetRequiredService<SessionCompletionService>()
                    .CompleteDueAsync(DateTime.UtcNow, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex.GetBaseException() is Npgsql.PostgresException { SqlState: "40001" or "40P01" })
            { logger.LogWarning("Dersler başka bir işlemle değişti; otomatik tamamlama sonraki çalışmada tekrar denenecek."); }
            catch (Exception ex) { logger.LogError(ex, "Süre dolan dersler tamamlandıya çevrilemedi."); }

            try
            {
                using var scope = scopeFactory.CreateScope();
                var expired = await UnpaidOrderExpiry.ExpireAsync(
                    scope.ServiceProvider.GetRequiredService<NO23.Web.Data.ApplicationDbContext>(), DateTime.UtcNow, stoppingToken);
                if (expired > 0) logger.LogInformation("{Count} ödenmemiş sipariş otomatik iptal edildi; stok iade edildi.", expired);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Ödenmemiş siparişler iptal edilemedi."); }

            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
