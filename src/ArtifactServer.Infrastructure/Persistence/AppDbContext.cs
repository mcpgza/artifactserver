using System.Text.Json;
using ArtifactServer.Domain.Forms;
using ArtifactServer.Domain.Locks;
using ArtifactServer.Domain.Templates;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ArtifactServer.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public DbSet<Form> Forms => Set<Form>();
    public DbSet<Submission> Submissions => Set<Submission>();
    public DbSet<ResourceLock> ResourceLocks => Set<ResourceLock>();
    public DbSet<FormTemplate> Templates => Set<FormTemplate>();
    public DbSet<FormTemplateVersion> TemplateVersions => Set<FormTemplateVersion>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Form>(e =>
        {
            e.ToTable("forms");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Slug).HasColumnName("slug").HasMaxLength(Form.MaxSlugLength).IsRequired();
            e.HasIndex(x => x.Slug).IsUnique();
            e.Property(x => x.Title).HasColumnName("title").HasMaxLength(Form.MaxTitleLength).IsRequired();
            e.Property(x => x.Description).HasColumnName("description").HasMaxLength(Form.MaxDescriptionLength);
            e.Property(x => x.Html).HasColumnName("html").IsRequired();
            e.Property(x => x.IsOpen).HasColumnName("is_open");
            e.Property(x => x.ShareLatestSubmission).HasColumnName("share_latest_submission");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.Property(x => x.Fields).HasColumnName("fields").HasColumnType("jsonb")
                .HasConversion(JsonConverter<List<FormField>>(), JsonComparer<List<FormField>>());
            e.Property(x => x.TemplateId).HasColumnName("template_id");
            e.Property(x => x.TemplateVersion).HasColumnName("template_version");
            e.Property(x => x.Parameters).HasColumnName("parameters").HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb")
                .HasConversion(JsonConverter<Dictionary<string, string>>(), JsonComparer<Dictionary<string, string>>());
            e.HasIndex(x => x.TemplateId);
            // The service detaches instances before deleting a template; SetNull is the safety net.
            e.HasOne<FormTemplate>().WithMany().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<FormTemplate>(e =>
        {
            e.ToTable("form_templates");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Slug).HasColumnName("slug").HasMaxLength(FormTemplate.MaxSlugLength).IsRequired();
            e.HasIndex(x => x.Slug).IsUnique();
            e.Property(x => x.Title).HasColumnName("title").HasMaxLength(FormTemplate.MaxTitleLength).IsRequired();
            e.Property(x => x.Description).HasColumnName("description").HasMaxLength(FormTemplate.MaxDescriptionLength);
            e.Property(x => x.LatestVersion).HasColumnName("latest_version");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        });

        b.Entity<FormTemplateVersion>(e =>
        {
            e.ToTable("form_template_versions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TemplateId).HasColumnName("template_id");
            e.Property(x => x.Number).HasColumnName("number");
            e.HasIndex(x => new { x.TemplateId, x.Number }).IsUnique();
            e.Property(x => x.Html).HasColumnName("html").IsRequired();
            e.Property(x => x.Parameters).HasColumnName("parameters").HasColumnType("jsonb")
                .HasConversion(JsonConverter<List<TemplateParameter>>(), JsonComparer<List<TemplateParameter>>());
            e.Property(x => x.Fields).HasColumnName("fields").HasColumnType("jsonb")
                .HasConversion(JsonConverter<List<FormField>>(), JsonComparer<List<FormField>>());
            e.Property(x => x.ChangeNote).HasColumnName("change_note").HasMaxLength(FormTemplateVersion.MaxChangeNoteLength);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasOne<FormTemplate>().WithMany().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Submission>(e =>
        {
            e.ToTable("submissions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.FormId).HasColumnName("form_id");
            e.Property(x => x.SubmittedAt).HasColumnName("submitted_at");
            e.Property(x => x.Data).HasColumnName("data").HasColumnType("jsonb")
                .HasConversion(JsonConverter<Dictionary<string, string[]>>(), JsonComparer<Dictionary<string, string[]>>());
            e.HasIndex(x => new { x.FormId, x.SubmittedAt });
            e.HasOne<Form>().WithMany().HasForeignKey(x => x.FormId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ResourceLock>(e =>
        {
            e.ToTable("resource_locks");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasColumnName("key").HasMaxLength(ResourceLock.MaxKeyLength);
            e.Property(x => x.Owner).HasColumnName("owner").HasMaxLength(ResourceLock.MaxOwnerLength).IsRequired();
            e.Property(x => x.Token).HasColumnName("token");
            e.Property(x => x.Note).HasColumnName("note").HasMaxLength(ResourceLock.MaxNoteLength);
            e.Property(x => x.AcquiredAt).HasColumnName("acquired_at");
            e.Property(x => x.ExpiresAt).HasColumnName("expires_at");
            e.HasIndex(x => x.ExpiresAt);
        });
    }

    private static ValueConverter<T, string> JsonConverter<T>() where T : new() => new(
        v => JsonSerializer.Serialize(v, Json),
        v => JsonSerializer.Deserialize<T>(v, Json) ?? new T());

    // Deep comparison by serialized form, so in-place mutations of the collections are detected.
    private static ValueComparer<T> JsonComparer<T>() where T : new() => new(
        (a, c) => JsonSerializer.Serialize(a, Json) == JsonSerializer.Serialize(c, Json),
        v => JsonSerializer.Serialize(v, Json).GetHashCode(),
        v => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, Json), Json) ?? new T());
}
