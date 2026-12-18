using System.Text.Json;
using ArtifactServer.Domain.Chats;
using ArtifactServer.Domain.Forms;
using ArtifactServer.Domain.Locks;
using ArtifactServer.Domain.Templates;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ArtifactServer.Infrastructure.Persistence;

/// <summary>
/// The PostgreSQL context (migrations in Persistence/Migrations). <see cref="SqliteAppDbContext"/> derives from it with
/// its own migrations; the model differs only in column types (see <see cref="IsPostgres"/>).
/// </summary>
public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    protected AppDbContext(DbContextOptions options) : base(options) { }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public DbSet<Form> Forms => Set<Form>();
    public DbSet<Submission> Submissions => Set<Submission>();
    public DbSet<ResourceLock> ResourceLocks => Set<ResourceLock>();
    public DbSet<FormTemplate> Templates => Set<FormTemplate>();
    public DbSet<FormTemplateVersion> TemplateVersions => Set<FormTemplateVersion>();
    public DbSet<Chat> Chats => Set<Chat>();
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
    public DbSet<ChatAttachment> ChatAttachments => Set<ChatAttachment>();

    private bool IsPostgres => Database.IsNpgsql();

    /// <summary>jsonb on PostgreSQL; on other providers the converters' JSON text goes into a plain text column.</summary>
    private string? JsonColumn => IsPostgres ? "jsonb" : null;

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
            e.Property(x => x.Fields).HasColumnName("fields").HasColumnType(JsonColumn)
                .HasConversion(JsonConverter<List<FormField>>(), JsonComparer<List<FormField>>());
            e.Property(x => x.TemplateId).HasColumnName("template_id");
            e.Property(x => x.TemplateVersion).HasColumnName("template_version");
            e.Property(x => x.Parameters).HasColumnName("parameters").HasColumnType(JsonColumn).HasDefaultValueSql(IsPostgres ? "'{}'::jsonb" : "'{}'")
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
            e.Property(x => x.Parameters).HasColumnName("parameters").HasColumnType(JsonColumn)
                .HasConversion(JsonConverter<List<TemplateParameter>>(), JsonComparer<List<TemplateParameter>>());
            e.Property(x => x.Fields).HasColumnName("fields").HasColumnType(JsonColumn)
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
            e.Property(x => x.Data).HasColumnName("data").HasColumnType(JsonColumn)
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

        b.Entity<Chat>(e =>
        {
            e.ToTable("chats");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Title).HasColumnName("title").HasMaxLength(Chat.MaxTitleLength).IsRequired();
            e.Property(x => x.Token).HasColumnName("token").HasMaxLength(Chat.TokenLength).IsRequired();
            e.HasIndex(x => x.Token).IsUnique();
            e.Property(x => x.LinkRevoked).HasColumnName("link_revoked");
            // Concurrency token: two messages saved at once cannot take the same number.
            e.Property(x => x.MessageCount).HasColumnName("message_count").IsConcurrencyToken();
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        });

        b.Entity<ChatMessage>(e =>
        {
            e.ToTable("chat_messages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.ChatId).HasColumnName("chat_id");
            e.Property(x => x.Number).HasColumnName("number");
            e.HasIndex(x => new { x.ChatId, x.Number }).IsUnique();
            e.Property(x => x.Author).HasColumnName("author").HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Text).HasColumnName("text");
            e.Property(x => x.Choices).HasColumnName("choices").HasColumnType(JsonColumn)
                .HasConversion(JsonConverter<List<ChatChoice>>(), JsonComparer<List<ChatChoice>>());
            e.Property(x => x.MultipleChoice).HasColumnName("multiple_choice");
            e.Property(x => x.FormHtml).HasColumnName("form_html");
            // One answer per question; unanswered rows (NULL) do not collide.
            e.Property(x => x.ReplyToId).HasColumnName("reply_to_id");
            e.HasIndex(x => x.ReplyToId).IsUnique();
            e.Property(x => x.Values).HasColumnName("answer_values").HasColumnType(JsonColumn)
                .HasConversion(JsonConverter<Dictionary<string, string[]>>(), JsonComparer<Dictionary<string, string[]>>());
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Ignore(x => x.IsQuestion);
            e.HasOne<Chat>().WithMany().HasForeignKey(x => x.ChatId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ChatAttachment>(e =>
        {
            e.ToTable("chat_attachments");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.ChatId).HasColumnName("chat_id");
            e.Property(x => x.MessageId).HasColumnName("message_id");
            e.HasIndex(x => x.MessageId);
            e.HasIndex(x => x.ChatId);
            e.Property(x => x.FileName).HasColumnName("file_name").HasMaxLength(ChatAttachment.MaxFileNameLength).IsRequired();
            e.Property(x => x.ContentType).HasColumnName("content_type").HasMaxLength(ChatAttachment.MaxContentTypeLength).IsRequired();
            e.Property(x => x.Size).HasColumnName("size");
            e.Property(x => x.Content).HasColumnName("content").IsRequired();
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasOne<ChatMessage>().WithMany().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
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
