using DocDrop.DataMigrator;
using DocDrop.Documents.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// Configuration contract: ConnectionStrings:Documents, nothing else. ECS injects it as
// ConnectionStrings__Documents from the Terraform-owned SecureString; Aspire injects it from WithReference.
var builder = Host.CreateApplicationBuilder(args);

string connectionString;
try
{
    connectionString = builder.Configuration.GetDocumentsConnectionString();
}
catch (InvalidOperationException exception)
{
    await Console.Error.WriteLineAsync(exception.Message);
    return ExitCodes.InvalidConfiguration;
}

builder.Services.AddDbContext<DocumentsDbContext>(options => options.UseDocumentsDatabase(connectionString));
builder.Services.AddScoped<LegacySchemaAdoption>();
builder.Services.AddScoped<DatabaseMigrator>();

using var host = builder.Build();
var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
var logger = host.Services.GetRequiredService<ILogger<DatabaseMigrator>>();

// Starting the host wires SIGTERM and Ctrl+C to ApplicationStopping, which cancels the migration.
// ECS sends SIGTERM when the task is stopped; PostgreSQL rolls back the interrupted migration's transaction.
await host.StartAsync(lifetime.ApplicationStopping);

try
{
    await using var scope = host.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<DatabaseMigrator>().MigrateAsync(lifetime.ApplicationStopping);
    return ExitCodes.Success;
}
catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested)
{
    logger.LogError("Migration cancelled before completion.");
    return ExitCodes.Cancelled;
}
catch (Exception exception)
{
    logger.LogError(exception, "Migration failed.");
    return ExitCodes.Failed;
}
finally
{
    await host.StopAsync(CancellationToken.None);
}
