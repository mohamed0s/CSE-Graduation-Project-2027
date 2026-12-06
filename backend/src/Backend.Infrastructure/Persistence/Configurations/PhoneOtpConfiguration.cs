using Backend.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Infrastructure.Persistence.Configurations;

public class PhoneOtpConfiguration : IEntityTypeConfiguration<PhoneOtp>
{
    public void Configure(EntityTypeBuilder<PhoneOtp> builder)
    {
        builder.ToTable("phone_otps", t =>
        {
            t.HasCheckConstraint("ck_phone_otps_attempts", "attempts >= 0 AND attempts <= max_attempts");
            t.HasCheckConstraint("ck_phone_otps_state", "NOT (consumed_at IS NOT NULL AND invalidated_at IS NOT NULL)");
            t.HasCheckConstraint("ck_phone_otps_expiry", "expires_at > created_at");
        });

        builder.HasKey(o => o.Id).HasName("pk_phone_otps");

        builder.Property(o => o.Id)
            .HasColumnName("id")
            .HasColumnType("uuid")
            .HasDefaultValueSql("gen_random_uuid()");

        builder.Property(o => o.UserId)
            .HasColumnName("user_id")
            .HasColumnType("uuid")
            .IsRequired();

        builder.Property(o => o.PhoneNumber)
            .HasColumnName("phone_number")
            .HasColumnType("varchar(30)")
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(o => o.OtpHash)
            .HasColumnName("otp_hash")
            .HasColumnType("varchar(64)")
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(o => o.ExpiresAt)
            .HasColumnName("expires_at")
            .HasColumnType("timestamptz")
            .IsRequired();

        builder.Property(o => o.ResendAvailableAt)
            .HasColumnName("resend_available_at")
            .HasColumnType("timestamptz")
            .IsRequired();

        builder.Property(o => o.Attempts)
            .HasColumnName("attempts")
            .HasColumnType("integer")
            .HasDefaultValue(0)
            .IsRequired();

        builder.Property(o => o.MaxAttempts)
            .HasColumnName("max_attempts")
            .HasColumnType("integer")
            .HasDefaultValue(5)
            .IsRequired();

        builder.Property(o => o.DeliveryFailed)
            .HasColumnName("delivery_failed")
            .HasColumnType("boolean")
            .HasDefaultValue(false)
            .IsRequired();

        builder.Property(o => o.ConsumedAt)
            .HasColumnName("consumed_at")
            .HasColumnType("timestamptz");

        builder.Property(o => o.InvalidatedAt)
            .HasColumnName("invalidated_at")
            .HasColumnType("timestamptz");

        builder.Property(o => o.CreatedAt)
            .HasColumnName("created_at")
            .HasColumnType("timestamptz")
            .HasDefaultValueSql("now()")
            .IsRequired();

        builder.HasIndex(o => new { o.UserId, o.CreatedAt })
            .HasDatabaseName("ix_phone_otps_user_id_created_at");

        builder.HasIndex(o => o.ExpiresAt)
            .HasDatabaseName("ix_phone_otps_expires_at");

        builder.HasIndex(o => o.UserId)
            .IsUnique()
            .HasFilter("consumed_at IS NULL AND invalidated_at IS NULL")
            .HasDatabaseName("uq_phone_otps_active_user");

        builder.HasIndex(o => o.PhoneNumber)
            .IsUnique()
            .HasFilter("consumed_at IS NULL AND invalidated_at IS NULL")
            .HasDatabaseName("uq_phone_otps_active_phone");

        builder.HasOne(o => o.User)
            .WithMany(u => u.PhoneOtps)
            .HasForeignKey(o => o.UserId)
            .HasConstraintName("fk_phone_otps_users_user_id")
            .OnDelete(DeleteBehavior.Cascade);
    }
}
