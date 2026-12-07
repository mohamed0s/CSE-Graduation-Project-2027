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

namespace Backend.Application.Common.Interfaces;

/// <summary>
/// Abstraction over the PostgreSQL database context for Application services.
/// </summary>
public interface IAppDbContext
{
    DbSet<User> Users { get; }
    DbSet<Role> Roles { get; }
    DbSet<UserRole> UserRoles { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<PhoneOtp> PhoneOtps { get; }
    DbSet<PasswordResetToken> PasswordResetTokens { get; }
    DbSet<CustomerProfile> CustomerProfiles { get; }

    DbSet<Zone> Zones { get; }
    DbSet<AdministrativeLocation> AdministrativeLocations { get; }
    DbSet<Provider> Providers { get; }
    DbSet<ProviderLocation> ProviderLocations { get; }

    DbSet<ServiceCategory> ServiceCategories { get; }
    DbSet<Service> Services { get; }
    DbSet<GeneralProvider> GeneralProviders { get; }
    DbSet<ServiceRequest> ServiceRequests { get; }
    DbSet<ServiceRequestStatusHistory> ServiceRequestStatusHistories { get; }

    DbSet<Restaurant> Restaurants { get; }
    DbSet<RestaurantLocationSettings> RestaurantLocationSettings { get; }
    DbSet<RestaurantOperatingHours> RestaurantOperatingHours { get; }
    DbSet<MenuCategory> MenuCategories { get; }
    DbSet<MenuItem> MenuItems { get; }
    DbSet<FoodOrder> FoodOrders { get; }
    DbSet<FoodOrderItem> FoodOrderItems { get; }
    DbSet<FoodOrderStatusHistory> FoodOrderStatusHistories { get; }
    DbSet<FoodOrderDeliveryInfo> FoodOrderDeliveryInfos { get; }

    DbSet<MedicalSpecialty> MedicalSpecialties { get; }
    DbSet<HealthcareProvider> HealthcareProviders { get; }
    DbSet<HealthcareLocationSettings> HealthcareLocationSettings { get; }
    DbSet<ProviderSchedule> ProviderSchedules { get; }
    DbSet<ScheduleException> ScheduleExceptions { get; }
    DbSet<HealthcareAppointment> HealthcareAppointments { get; }
    DbSet<AppointmentStatusHistory> AppointmentStatusHistories { get; }

    DbSet<Notification> Notifications { get; }
    DbSet<NotificationPreference> NotificationPreferences { get; }
    DbSet<Review> Reviews { get; }

    Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default);
    Task LockUserForUpdateAsync(Guid userId, CancellationToken cancellationToken = default);
    Task LockPhoneScopeAsync(string normalizedPhone, CancellationToken cancellationToken = default);
    Task LockRegistrationScopeAsync(string normalizedEmail, string normalizedPhone, CancellationToken cancellationToken = default);
    Task LockAdministrativeLocationsImportAsync(CancellationToken cancellationToken = default);
    Task<int> TryConsumePasswordResetTokenAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken = default);
    IQueryable<AdministrativeLocation> SearchAdministrativeLocations(string searchTerm);
    bool IsUniqueConstraintViolation(DbUpdateException exception);
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
