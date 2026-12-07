using Backend.Domain.Geography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Infrastructure.Persistence.Configurations;

public class AdministrativeLocationConfiguration : IEntityTypeConfiguration<AdministrativeLocation>
{
    public void Configure(EntityTypeBuilder<AdministrativeLocation> builder)
    {
        builder.ToTable("administrative_locations", t =>
        {
            t.HasCheckConstraint("ck_administrative_locations_level", "level IN ('GOVERNORATE','DISTRICT','SHIYAKHA')");
            t.HasCheckConstraint("ck_administrative_locations_latitude", "latitude >= -90 AND latitude <= 90");
            t.HasCheckConstraint("ck_administrative_locations_longitude", "longitude >= -180 AND longitude <= 180");
            t.HasCheckConstraint(
                "ck_administrative_locations_parent_by_level",
                "(level = 'GOVERNORATE' AND parent_id IS NULL) OR (level <> 'GOVERNORATE' AND parent_id IS NOT NULL)");
        });

        builder.HasKey(l => l.Id).HasName("pk_administrative_locations");

        builder.Property(l => l.Id)
            .HasColumnName("id")
            .HasColumnType("varchar(32)")
            .HasMaxLength(32)
            .ValueGeneratedNever()
            .IsRequired();

        builder.Property(l => l.NameEn)
            .HasColumnName("name_en")
            .HasColumnType("varchar(200)")
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(l => l.NameLocal)
            .HasColumnName("name_local")
            .HasColumnType("varchar(200)")
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(l => l.Slug)
            .HasColumnName("slug")
            .HasColumnType("varchar(200)")
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(l => l.Latitude)
            .HasColumnName("latitude")
            .HasColumnType("double precision")
            .IsRequired();

        builder.Property(l => l.Longitude)
            .HasColumnName("longitude")
            .HasColumnType("double precision")
            .IsRequired();

        builder.Property(l => l.Level)
            .HasColumnName("level")
            .HasColumnType("varchar(30)")
            .HasMaxLength(30)
            .HasConversion<string>()
            .IsRequired();

        builder.Property(l => l.ParentId)
            .HasColumnName("parent_id")
            .HasColumnType("varchar(32)")
            .HasMaxLength(32);

        builder.Property(l => l.IsActive)
            .HasColumnName("is_active")
            .HasColumnType("boolean")
            .HasDefaultValue(true)
            .IsRequired();

        builder.Property(l => l.SourceName)
            .HasColumnName("source_name")
            .HasColumnType("varchar(100)")
            .HasMaxLength(100)
            .HasDefaultValue("OCHA COD-AB (HDX)")
            .IsRequired();

        builder.Property(l => l.SourceVersion)
            .HasColumnName("source_version")
            .HasColumnType("varchar(32)")
            .HasMaxLength(32)
            .HasDefaultValue("1.0.0")
            .IsRequired();

        builder.Property(l => l.IsManuallyManaged)
            .HasColumnName("is_manually_managed")
            .HasColumnType("boolean")
            .HasDefaultValue(false)
            .IsRequired();

        builder.Property(l => l.CreatedAt)
            .HasColumnName("created_at")
            .HasColumnType("timestamptz")
            .HasDefaultValueSql("now()")
            .IsRequired();

        builder.Property(l => l.UpdatedAt)
            .HasColumnName("updated_at")
            .HasColumnType("timestamptz")
            .HasDefaultValueSql("now()")
            .IsRequired();

        builder.HasIndex(l => l.Slug)
            .IsUnique()
            .HasDatabaseName("uq_administrative_locations_slug");

        builder.HasIndex(l => l.ParentId)
            .HasDatabaseName("ix_administrative_locations_parent_id");

        builder.HasIndex(l => new { l.Level, l.IsActive })
            .HasDatabaseName("ix_administrative_locations_level_is_active");

        builder.HasIndex(l => new { l.ParentId, l.Level, l.IsActive })
            .HasDatabaseName("ix_administrative_locations_parent_id_level_is_active");

        builder.HasIndex(l => l.NameEn)
            .HasDatabaseName("ix_administrative_locations_name_en");

        builder.HasIndex(l => l.NameLocal)
            .HasDatabaseName("ix_administrative_locations_name_local");

        builder.HasOne(l => l.Parent)
            .WithMany(l => l.Children)
            .HasForeignKey(l => l.ParentId)
            .HasConstraintName("fk_administrative_locations_administrative_locations_parent_id")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
