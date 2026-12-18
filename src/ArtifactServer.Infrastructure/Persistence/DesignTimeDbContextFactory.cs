using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ArtifactServer.Infrastructure.Persistence;

/// <summary>Used only by `dotnet ef migrations add --context AppDbContext`, which does not connect to the database.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=artifactserver_design")
            .Options);
}

/// <summary>
/// Used only by `dotnet ef migrations add --context SqliteAppDbContext --output-dir Persistence/SqliteMigrations`.
/// </summary>
internal sealed class SqliteDesignTimeDbContextFactory : IDesignTimeDbContextFactory<SqliteAppDbContext>
{
    public SqliteAppDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SqliteAppDbContext>()
            .UseSqlite("Data Source=artifactserver_design.db")
            .Options);
}
