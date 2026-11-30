using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace UniversityRegistration.Infrastructure;

// Connectivity only: no schema inspection, migrations, writes or EF tracking.
public sealed class DatabaseReadiness(IConfiguration configuration) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var settings = new SqlConnectionStringBuilder(configuration.GetConnectionString("UniversityDatabase"))
                { ConnectTimeout = 3 };
            await using var connection = new SqlConnection(settings.ConnectionString);
            await connection.OpenAsync(deadline.Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1;";
            command.CommandTimeout = 2;
            return (int?)await command.ExecuteScalarAsync(deadline.Token) == 1
                ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
        }
        catch (Exception)
        {
            // No provider diagnostics/credentials in health responses or logs.
            // Cancellation means not ready; never success.
            return HealthCheckResult.Unhealthy();
        }
    }
}
