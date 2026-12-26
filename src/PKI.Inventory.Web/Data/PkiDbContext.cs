using Microsoft.EntityFrameworkCore;

namespace PKI.Inventory.Web.Data;

public sealed class PkiDbContext(DbContextOptions<PkiDbContext> options) : DbContext(options)
{
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<AppUser> AppUsers => Set<AppUser>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<AuditLogEntry> AuditLog => Set<AuditLogEntry>();
    public DbSet<PkiType> PkiTypes => Set<PkiType>();
    public DbSet<Manufacturer> Manufacturers => Set<Manufacturer>();
    public DbSet<Country> Countries => Set<Country>();
    public DbSet<ProductModel> ProductModels => Set<ProductModel>();
    public DbSet<Item> Items => Set<Item>();
    public DbSet<CompositionPosition> CompositionPositions => Set<CompositionPosition>();
    public DbSet<FinishedProduct> FinishedProducts => Set<FinishedProduct>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var project = modelBuilder.Entity<Project>();
        project.ToTable("projects", "public");
        project.HasKey(x => x.Id);
        project.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
        project.Property(x => x.Name).HasColumnName("name").IsRequired();
        project.Property(x => x.CreatedAt).HasColumnName("created_at");
        project.Property(x => x.Status).HasColumnName("status");
        project.Property(x => x.ContractNumber).HasColumnName("contract_number");

        var finished = modelBuilder.Entity<FinishedProduct>();
        finished.ToTable("finished_products", "public");
        finished.HasKey(x => x.Id);
        finished.Property(x => x.Id).HasColumnName("id");
        finished.Property(x => x.ItemId).HasColumnName("item_id");
        finished.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Cascade);

        var user = modelBuilder.Entity<AppUser>();
        user.ToTable("app_users", "public");
        user.HasKey(x => x.Id);
        user.Property(x => x.Id).HasColumnName("id");
        user.Property(x => x.UserName).HasColumnName("username").IsRequired();
        user.Property(x => x.PasswordHash).HasColumnName("password_hash").IsRequired();
        user.Property(x => x.Role).HasColumnName("role").IsRequired();
        user.Property(x => x.IsBlocked).HasColumnName("is_blocked");
        user.Property(x => x.LastLoginAt).HasColumnName("last_login_at");
        user.Property(x => x.CreatedAt).HasColumnName("created_at");

        var session = modelBuilder.Entity<UserSession>();
        session.ToTable("user_sessions", "public");
        session.HasKey(x => x.Id);
        session.Property(x => x.Id).HasColumnName("id");
        session.Property(x => x.UserId).HasColumnName("user_id");
        session.Property(x => x.CreatedAt).HasColumnName("created_at");
        session.Property(x => x.LastSeenAt).HasColumnName("last_seen_at");
        session.Property(x => x.ExpiresAt).HasColumnName("expires_at");
        session.Property(x => x.EndedAt).HasColumnName("ended_at");
        session.Property(x => x.RemoteIp).HasColumnName("remote_ip").HasColumnType("inet");
        session.Property(x => x.UserAgent).HasColumnName("user_agent");
        session.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);

        var audit = modelBuilder.Entity<AuditLogEntry>();
        audit.ToTable("audit_log", "public");
        audit.HasKey(x => x.Id);
        audit.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
        audit.Property(x => x.ProjectId).HasColumnName("project_id");
        audit.Property(x => x.UserId).HasColumnName("user_id");
        audit.Property(x => x.Action).HasColumnName("action");
        audit.Property(x => x.EntityType).HasColumnName("entity_type");
        audit.Property(x => x.EntityId).HasColumnName("entity_id");
        audit.Property(x => x.Details).HasColumnName("details").HasColumnType("jsonb");
        audit.Property(x => x.CreatedAt).HasColumnName("created_at");

        var type = modelBuilder.Entity<PkiType>();
        type.ToTable("pki_types", "public");
        type.HasKey(x => x.Id);
        type.Property(x => x.Id).HasColumnName("id");
        type.Property(x => x.Name).HasColumnName("name");
        type.Property(x => x.Level).HasColumnName("level");

        var manufacturer = modelBuilder.Entity<Manufacturer>();
        manufacturer.ToTable("manufacturers", "public");
        manufacturer.HasKey(x => x.Id);
        manufacturer.Property(x => x.Id).HasColumnName("id");
        manufacturer.Property(x => x.Name).HasColumnName("name");

        var country = modelBuilder.Entity<Country>();
        country.ToTable("countries", "public");
        country.HasKey(x => x.Id);
        country.Property(x => x.Id).HasColumnName("id");
        country.Property(x => x.Name).HasColumnName("name");

        var model = modelBuilder.Entity<ProductModel>();
        model.ToTable("product_models", "public");
        model.HasKey(x => x.Id);
        model.Property(x => x.Id).HasColumnName("id");
        model.Property(x => x.PkiTypeId).HasColumnName("pki_type_id");
        model.Property(x => x.Name).HasColumnName("name");
        model.Property(x => x.ManufacturerId).HasColumnName("manufacturer_id");
        model.Property(x => x.CountryId).HasColumnName("country_id");
        model.HasOne<PkiType>().WithMany().HasForeignKey(x => x.PkiTypeId).OnDelete(DeleteBehavior.Restrict);
        model.HasOne<Manufacturer>().WithMany().HasForeignKey(x => x.ManufacturerId).OnDelete(DeleteBehavior.Restrict);
        model.HasOne<Country>().WithMany().HasForeignKey(x => x.CountryId).OnDelete(DeleteBehavior.Restrict);

        var item = modelBuilder.Entity<Item>();
        item.ToTable("items", "public");
        item.HasKey(x => x.Id);
        item.Property(x => x.Id).HasColumnName("id");
        item.Property(x => x.ProjectId).HasColumnName("project_id");
        item.Property(x => x.ProductModelId).HasColumnName("product_model_id");
        item.Property(x => x.Designation).HasColumnName("designation");
        item.Property(x => x.SerialNumber).HasColumnName("serial_number");
        item.Property(x => x.Note).HasColumnName("note");
        item.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        item.HasOne<ProductModel>().WithMany().HasForeignKey(x => x.ProductModelId).OnDelete(DeleteBehavior.Restrict);

        var position = modelBuilder.Entity<CompositionPosition>();
        position.ToTable("composition_positions", "public");
        position.HasKey(x => x.Id);
        position.Property(x => x.Id).HasColumnName("id");
        position.Property(x => x.ParentItemId).HasColumnName("parent_item_id");
        position.Property(x => x.ChildItemId).HasColumnName("child_item_id");
        position.Property(x => x.DesignationSnapshot).HasColumnName("designation_snapshot");
        position.Property(x => x.TypeSnapshot).HasColumnName("type_snapshot");
        position.Property(x => x.ModelSnapshot).HasColumnName("model_snapshot");
        position.Property(x => x.ManufacturerSnapshot).HasColumnName("manufacturer_snapshot");
        position.Property(x => x.CountrySnapshot).HasColumnName("country_snapshot");
        position.Property(x => x.SerialSnapshot).HasColumnName("serial_snapshot");
        position.Property(x => x.Quantity).HasColumnName("quantity");
        position.Property(x => x.Note).HasColumnName("note");
        position.Property(x => x.PositionOrder).HasColumnName("position_order");
        position.Property(x => x.LinkMode).HasColumnName("link_mode").HasDefaultValue(true);
        position.HasOne<Item>().WithMany().HasForeignKey(x => x.ParentItemId).OnDelete(DeleteBehavior.Cascade);
        position.HasOne<Item>().WithMany().HasForeignKey(x => x.ChildItemId).OnDelete(DeleteBehavior.SetNull);
    }
}
