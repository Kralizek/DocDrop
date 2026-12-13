using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

namespace DocDrop.Documents.Persistence;

/// <summary>
/// The persistence contract shared by every consumer of the documents database: the API, the processor
/// and the data migrator all read the connection string <c>ConnectionStrings:Documents</c>.
/// </summary>
public static class DocumentsDatabase
{
    public const string ConnectionStringName = "Documents";

    /// <summary>Reads and validates <c>ConnectionStrings:Documents</c>. Does not connect.</summary>
    public static string GetDocumentsConnectionString(this IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName);

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException($"The '{ConnectionStringName}' connection string is not configured.");
        }

        try
        {
            _ = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException exception)
        {
            // The message names the offending keyword, never the value.
            throw new InvalidOperationException($"The '{ConnectionStringName}' connection string is not valid: {exception.Message}", exception);
        }

        return connectionString;
    }

    public static DbContextOptionsBuilder UseDocumentsDatabase(this DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(connectionString);

    /// <summary>
    /// Registers a pooled <see cref="DocumentsDbContext"/> and the scoped <see cref="IDocumentStore"/>.
    /// The connection string is read when the options are first resolved; resolve
    /// <see cref="DbContextOptions{TContext}"/> at startup to fail fast on a missing value.
    /// Pooling reuses context instances; Npgsql pools the physical connections per connection string.
    /// </summary>
    public static IServiceCollection AddDocumentStore(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContextPool<DocumentsDbContext>(options => options.UseDocumentsDatabase(configuration.GetDocumentsConnectionString()));
        services.AddScoped<IDocumentStore, EfDocumentStore>();

        return services;
    }
}
