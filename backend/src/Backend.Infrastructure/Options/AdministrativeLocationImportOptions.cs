namespace Backend.Infrastructure.Options;

public sealed class AdministrativeLocationImportOptions
{
    public const string SectionName = "AdministrativeLocationImport";

    /// <summary>
    /// Path to the Egypt administrative divisions JSON dataset (absolute or relative to AppContext.BaseDirectory).
    /// </summary>
    public string DatasetPath { get; set; } = Path.Combine("Data", "egypt-administrative-divisions.json");
}
