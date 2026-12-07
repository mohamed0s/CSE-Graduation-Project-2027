namespace Backend.Domain.Geography;

/// <summary>
/// Read-only reference entity representing an official Egyptian administrative division
/// (Governorate, District, or Shiyakha) from the OCHA COD-AB dataset.
/// Separate from <see cref="Zone"/>, which models FINDA service coverage polygons.
/// </summary>
public class AdministrativeLocation
{
    /// <summary>
    /// Official OCHA COD-AB string identifier (e.g., "EG01", "EG1309", "EG120918").
    /// </summary>
    public string Id { get; set; } = string.Empty;

    public string NameEn { get; set; } = string.Empty;
    public string NameLocal { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public AdministrativeLevel Level { get; set; }
    public string? ParentId { get; set; }
    public bool IsActive { get; set; } = true;

    public string SourceName { get; set; } = "OCHA COD-AB (HDX)";
    public string SourceVersion { get; set; } = "1.0.0";
    public bool IsManuallyManaged { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public AdministrativeLocation? Parent { get; set; }
    public ICollection<AdministrativeLocation> Children { get; set; } = new List<AdministrativeLocation>();
}
