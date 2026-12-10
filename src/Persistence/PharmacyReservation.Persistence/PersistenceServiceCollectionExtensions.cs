using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PharmacyReservation.BuildingBlocks.Persistence;

namespace PharmacyReservation.Persistence;

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    public bool ApplyMigrationsOnStartup { get; set; }
    public bool SeedDemoData { get; set; }

    /// <summary>How long the API host waits for SQL Server on startup before failing (e.g. a container still starting).</summary>
    public TimeSpan StartupTimeout { get; set; } = TimeSpan.FromSeconds(60);
}

public static class PersistenceServiceCollectionExtensions
{
    public static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<DatabaseOptions>().Bind(configuration.GetSection(DatabaseOptions.SectionName));
        services.AddDbContext<AppDbContext>((provider, options) =>
        {
            // Only appsettings.Development.json holds a connection string; other environments supply it from outside.
            var connectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString("Database");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    "ConnectionStrings:Database is not configured. Development reads it from appsettings.Development.json; " +
                    "other environments must set ConnectionStrings__Database (environment variable or secret store).");
            }

            options.UseSqlServer(connectionString);
        });

        // Modules depend on the base type, so they do not reference this project.
        services.AddScoped<DbContext>(provider => provider.GetRequiredService<AppDbContext>());
        return services;
    }

    /// <summary>Applies migrations and seeds demo data, when enabled. Run by the API host only.</summary>
    public static async Task InitializeDatabaseAsync(this IHost host, CancellationToken cancellationToken = default)
    {
        var options = host.Services.GetRequiredService<IOptions<DatabaseOptions>>().Value;
        if (!options.ApplyMigrationsOnStartup && !options.SeedDemoData)
        {
            return;
        }

        await using var scope = host.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await WaitForServerAsync(host, dbContext, options.StartupTimeout, cancellationToken);

        if (options.ApplyMigrationsOnStartup)
        {
            await dbContext.Database.MigrateAsync(cancellationToken);
        }

        if (options.SeedDemoData)
        {
            foreach (var seeder in scope.ServiceProvider.GetServices<IDataSeeder>())
            {
                await seeder.SeedAsync(dbContext, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Waits until SQL Server accepts connections. Connects to <c>master</c>, because the application database
    /// does not exist before the first migration. Fails with a clear message after <paramref name="timeout"/>.
    /// </summary>
    private static async Task WaitForServerAsync(IHost host, AppDbContext dbContext, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PersistenceServiceCollectionExtensions));
        var connectionString = new SqlConnectionStringBuilder(dbContext.Database.GetConnectionString())
        {
            InitialCatalog = "master",
            ConnectTimeout = 5,
        };
        var deadline = DateTime.UtcNow + timeout;

        while (true)
        {
            try
            {
                await using var connection = new SqlConnection(connectionString.ConnectionString);
                await connection.OpenAsync(cancellationToken);
                return;
            }
            catch (SqlException exception) when (DateTime.UtcNow < deadline)
            {
                logger.LogInformation("Waiting for SQL Server at {DataSource}: {Reason}", connectionString.DataSource, exception.Message);
            }
            catch (SqlException exception)
            {
                throw new InvalidOperationException(
                    $"SQL Server at '{connectionString.DataSource}' is not reachable after {timeout.TotalSeconds:0} s. " +
                    "Start it with 'docker compose up -d sqlserver' or check ConnectionStrings:Database.",
                    exception);
            }

            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }
    }

    /// <summary>
    /// Waits until the database is reachable and has no pending migrations.
    /// The Worker host never migrates; it waits for the API host (or a deployment step) to do it.
    /// </summary>
    public static async Task WaitForDatabaseAsync(this IHost host, CancellationToken cancellationToken = default)
    {
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PersistenceServiceCollectionExtensions));
        var delay = TimeSpan.FromSeconds(2);

        while (true)
        {
            try
            {
                await using var scope = host.Services.CreateAsyncScope();
                var database = scope.ServiceProvider.GetRequiredService<AppDbContext>().Database;
                var pending = (await database.GetPendingMigrationsAsync(cancellationToken)).ToList();
                if (pending.Count == 0)
                {
                    return;
                }

                logger.LogInformation("Waiting for {Count} pending database migration(s)", pending.Count);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogInformation("Waiting for the database: {Reason}", exception.Message);
            }

            await Task.Delay(delay, cancellationToken);
        }
    }
}
