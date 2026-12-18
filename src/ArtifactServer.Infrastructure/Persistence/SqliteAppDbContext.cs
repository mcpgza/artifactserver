using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ArtifactServer.Infrastructure.Persistence;

/// <summary>
/// The SQLite variant of <see cref="AppDbContext"/>, with its own migrations (Persistence/SqliteMigrations).
/// SQLite has no date type, and EF Core cannot compare or order DateTimeOffset values stored as text there, so every
/// DateTimeOffset is stored as UTC ticks (INTEGER): comparisons and ORDER BY then work in SQL. The offset is not
/// kept; the application only stores UTC times.
/// </summary>
public sealed class SqliteAppDbContext(DbContextOptions<SqliteAppDbContext> options) : AppDbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
    }

    internal sealed class UtcTicksConverter() : ValueConverter<DateTimeOffset, long>(
        v => v.UtcTicks,
        v => new DateTimeOffset(v, TimeSpan.Zero));
}
