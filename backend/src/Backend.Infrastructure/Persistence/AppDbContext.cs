using Backend.Application.Common.Interfaces;
using Backend.Domain.Common;
using Backend.Domain.Communication;
using Backend.Domain.Food;
using Backend.Domain.Geography;
using Backend.Domain.Healthcare;
using Backend.Domain.Identity;
using Backend.Domain.Marketplace;
using Backend.Domain.Providers;
using Backend.Domain.Reviews;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Backend.Infrastructure.Persistence;

/// <summary>
/// Primary EF Core DbContext for FINDA (PostgreSQL + PostGIS).
/// </summary>
public class AppDbContext : DbContext, IAppDbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PhoneOtp> PhoneOtps => Set<PhoneOtp>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<CustomerProfile> CustomerProfiles => Set<CustomerProfile>();

    public DbSet<Zone> Zones => Set<Zone>();
    public DbSet<AdministrativeLocation> AdministrativeLocations => Set<AdministrativeLocation>();
    public DbSet<Provider> Providers => Set<Provider>();
    public DbSet<ProviderLocation> ProviderLocations => Set<ProviderLocation>();

    public DbSet<ServiceCategory> ServiceCategories => Set<ServiceCategory>();
    public DbSet<Service> Services => Set<Service>();
    public DbSet<GeneralProvider> GeneralProviders => Set<GeneralProvider>();
    public DbSet<ServiceRequest> ServiceRequests => Set<ServiceRequest>();
    public DbSet<ServiceRequestStatusHistory> ServiceRequestStatusHistories => Set<ServiceRequestStatusHistory>();

    public DbSet<Restaurant> Restaurants => Set<Restaurant>();
    public DbSet<RestaurantLocationSettings> RestaurantLocationSettings => Set<RestaurantLocationSettings>();
    public DbSet<RestaurantOperatingHours> RestaurantOperatingHours => Set<RestaurantOperatingHours>();
    public DbSet<MenuCategory> MenuCategories => Set<MenuCategory>();
    public DbSet<MenuItem> MenuItems => Set<MenuItem>();
    public DbSet<FoodOrder> FoodOrders => Set<FoodOrder>();
    public DbSet<FoodOrderItem> FoodOrderItems => Set<FoodOrderItem>();
    public DbSet<FoodOrderStatusHistory> FoodOrderStatusHistories => Set<FoodOrderStatusHistory>();
    public DbSet<FoodOrderDeliveryInfo> FoodOrderDeliveryInfos => Set<FoodOrderDeliveryInfo>();

    public DbSet<MedicalSpecialty> MedicalSpecialties => Set<MedicalSpecialty>();
    public DbSet<HealthcareProvider> HealthcareProviders => Set<HealthcareProvider>();
    public DbSet<HealthcareLocationSettings> HealthcareLocationSettings => Set<HealthcareLocationSettings>();
    public DbSet<ProviderSchedule> ProviderSchedules => Set<ProviderSchedule>();
    public DbSet<ScheduleException> ScheduleExceptions => Set<ScheduleException>();
    public DbSet<HealthcareAppointment> HealthcareAppointments => Set<HealthcareAppointment>();
    public DbSet<AppointmentStatusHistory> AppointmentStatusHistories => Set<AppointmentStatusHistory>();

    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<Review> Reviews => Set<Review>();

    public Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default) =>
        Database.BeginTransactionAsync(cancellationToken);

    public async Task LockUserForUpdateAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (Database.IsNpgsql())
        {
            await Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM users WHERE id = {userId} FOR UPDATE",
                cancellationToken);
        }
    }

    public async Task LockPhoneScopeAsync(string normalizedPhone, CancellationToken cancellationToken = default)
    {
        if (Database.IsNpgsql())
        {
            await Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({normalizedPhone}, 0))",
                cancellationToken);
        }
    }

    public async Task LockRegistrationScopeAsync(string normalizedEmail, string normalizedPhone, CancellationToken cancellationToken = default)
    {
        if (!Database.IsNpgsql())
        {
            return;
        }

        var emailKey = $"email:{normalizedEmail}";
        var phoneKey = $"phone:{normalizedPhone}";
        var (first, second) = string.CompareOrdinal(emailKey, phoneKey) <= 0
            ? (emailKey, phoneKey)
            : (phoneKey, emailKey);

        await Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({first}, 0)), pg_advisory_xact_lock(hashtextextended({second}, 0))",
            cancellationToken);
    }

    public async Task LockAdministrativeLocationsImportAsync(CancellationToken cancellationToken = default)
    {
        if (Database.IsNpgsql())
        {
            await Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({"administrative_locations_import"}, 0))",
                cancellationToken);
        }
    }

    public Task<int> TryConsumePasswordResetTokenAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        return PasswordResetTokens
            .Where(t => t.TokenHash == tokenHash && t.UsedAt == null && t.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), cancellationToken);
    }

    [DbFunction("translate", IsBuiltIn = true)]
    public static string PgTranslate(string input, string fromChars, string toChars) =>
        throw new NotSupportedException();

    [DbFunction("regexp_replace", IsBuiltIn = true)]
    public static string PgRegexpReplace(string input, string pattern, string replacement, string flags) =>
        throw new NotSupportedException();

    public IQueryable<AdministrativeLocation> SearchAdministrativeLocations(string searchTerm)
    {
        var query = AdministrativeLocations.AsNoTracking().Where(l => l.IsActive);

        if (Database.IsNpgsql())
        {
            var escapedEn = searchTerm
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("%", "\\%", StringComparison.Ordinal)
                .Replace("_", "\\_", StringComparison.Ordinal);
            var patternEn = $"%{escapedEn}%";

            var normalizedAr = Backend.Application.Locations.ArabicTextNormalizer.Normalize(searchTerm);
            var escapedAr = normalizedAr
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("%", "\\%", StringComparison.Ordinal)
                .Replace("_", "\\_", StringComparison.Ordinal);
            var patternAr = $"%{escapedAr}%";

            return query.Where(l =>
                EF.Functions.ILike(l.NameEn, patternEn, "\\") ||
                EF.Functions.ILike(
                    PgTranslate(
                        PgRegexpReplace(l.NameLocal, "[\u064B-\u065F\u0670]", "", "g"),
                        "\u0623\u0625\u0622\u0649\u0629",
                        "\u0627\u0627\u0627\u064A\u0647"),
                    patternAr,
                    "\\"));
        }

        var lower = searchTerm.ToLowerInvariant();
        var normLower = Backend.Application.Locations.ArabicTextNormalizer.Normalize(searchTerm).ToLowerInvariant();
        return query.Where(l =>
            l.NameEn.ToLower().Contains(lower) ||
            l.NameLocal.ToLower().Contains(normLower));
    }

    public bool IsUniqueConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasPostgresExtension("postgis");
        modelBuilder.HasPostgresExtension("btree_gist");

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;

        foreach (var entry in ChangeTracker.Entries<AuditableEntity>())
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.CreatedAt == default)
                {
                    entry.Entity.CreatedAt = now;
                }
                entry.Entity.UpdatedAt = now;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAt = now;
            }
        }

        foreach (var entry in ChangeTracker.Entries<AdministrativeLocation>())
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.CreatedAt == default)
                {
                    entry.Entity.CreatedAt = now;
                }
                entry.Entity.UpdatedAt = now;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAt = now;
            }
        }

        return base.SaveChangesAsync(cancellationToken);
    }
}
