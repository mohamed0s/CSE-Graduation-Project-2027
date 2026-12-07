using System.Text.Json;
using System.Text.Json.Serialization;
using Backend.Application.Common.Interfaces;
using Backend.Application.Locations;
using Backend.Domain.Exceptions;
using Backend.Domain.Geography;
using Backend.Infrastructure.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backend.Infrastructure.Data;

public sealed class AdministrativeLocationImporter : IAdministrativeLocationImporter
{
    public const int ExpectedGovernorateCount = 27;
    public const int ExpectedDistrictCount = 365;
    public const int ExpectedShiyakhaCount = 5716;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IAppDbContext _db;
    private readonly AdministrativeLocationImportOptions _options;
    private readonly ILogger<AdministrativeLocationImporter> _logger;

    public AdministrativeLocationImporter(
        IAppDbContext db,
        IOptions<AdministrativeLocationImportOptions> options,
        ILogger<AdministrativeLocationImporter> logger)
    {
        _db = db;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<AdministrativeLocationImportResult> ImportFromFileAsync(
        string? filePath = null,
        CancellationToken cancellationToken = default)
    {
        var resolvedPath = ResolveDatasetPath(filePath);
        if (!File.Exists(resolvedPath))
        {
            throw new FileNotFoundException(
                $"Administrative locations dataset file was not found at '{resolvedPath}'.",
                resolvedPath);
        }

        await using var stream = File.OpenRead(resolvedPath);
        return await ImportFromStreamAsync(stream, cancellationToken);
    }

    public async Task<AdministrativeLocationImportResult> ImportFromStreamAsync(
        Stream jsonStream,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jsonStream);

        var dataset = await JsonSerializer.DeserializeAsync<AdministrativeLocationDataset>(
            jsonStream,
            JsonOptions,
            cancellationToken);

        if (dataset is null)
        {
            throw new DomainValidationException("Dataset JSON is empty or could not be deserialized.");
        }

        ValidateDataset(dataset);

        var sourceName = dataset.Meta!.Source!.Name!.Trim();
        var sourceVersion = dataset.Meta.Version!.Trim();

        var orderedRecords = new List<(AdministrativeLevel Level, DatasetRecord Record)>(
            ExpectedGovernorateCount + ExpectedDistrictCount + ExpectedShiyakhaCount);

        orderedRecords.AddRange(dataset.Data!.Governorate!.Select(r => (AdministrativeLevel.GOVERNORATE, r)));
        orderedRecords.AddRange(dataset.Data.District!.Select(r => (AdministrativeLevel.DISTRICT, r)));
        orderedRecords.AddRange(dataset.Data.Shiyakha!.Select(r => (AdministrativeLevel.SHIYAKHA, r)));

        await using var transaction = await _db.BeginTransactionAsync(cancellationToken);
        await _db.LockAdministrativeLocationsImportAsync(cancellationToken);

        var existingById = await _db.AdministrativeLocations
            .ToDictionaryAsync(l => l.Id, StringComparer.Ordinal, cancellationToken);

        var inserted = 0;
        var updated = 0;
        var skippedManuallyManaged = 0;
        var unchanged = 0;
        var slugUpdates = new List<(AdministrativeLocation Entity, string TargetSlug)>();
        var pendingInserts = new List<AdministrativeLocation>();

        foreach (var (level, record) in orderedRecords)
        {
            var id = record.Id!.Trim().ToUpperInvariant();
            var nameEn = record.NameEn!.Trim();
            var nameLocal = record.NameLocal!.Trim();
            var slug = record.Slug!.Trim();
            var parentId = string.IsNullOrWhiteSpace(record.ParentId)
                ? null
                : record.ParentId.Trim().ToUpperInvariant();

            if (!existingById.TryGetValue(id, out var existing))
            {
                var entity = new AdministrativeLocation
                {
                    Id = id,
                    NameEn = nameEn,
                    NameLocal = nameLocal,
                    Slug = slug,
                    Latitude = record.Lat!.Value,
                    Longitude = record.Lon!.Value,
                    Level = level,
                    ParentId = parentId,
                    IsActive = true,
                    SourceName = sourceName,
                    SourceVersion = sourceVersion,
                    IsManuallyManaged = false
                };

                pendingInserts.Add(entity);
                existingById[id] = entity;
                inserted++;
                continue;
            }

            if (existing.IsManuallyManaged)
            {
                skippedManuallyManaged++;
                continue;
            }

            var slugChanged = !string.Equals(existing.Slug, slug, StringComparison.Ordinal);
            var hasChanges =
                !string.Equals(existing.NameEn, nameEn, StringComparison.Ordinal) ||
                !string.Equals(existing.NameLocal, nameLocal, StringComparison.Ordinal) ||
                slugChanged ||
                !existing.Latitude.Equals(record.Lat!.Value) ||
                !existing.Longitude.Equals(record.Lon!.Value) ||
                existing.Level != level ||
                !string.Equals(existing.ParentId, parentId, StringComparison.Ordinal) ||
                !existing.IsActive ||
                !string.Equals(existing.SourceName, sourceName, StringComparison.Ordinal) ||
                !string.Equals(existing.SourceVersion, sourceVersion, StringComparison.Ordinal);

            if (!hasChanges)
            {
                unchanged++;
                continue;
            }

            existing.NameEn = nameEn;
            existing.NameLocal = nameLocal;
            if (slugChanged)
            {
                // Stage a temporary unique slug first so swapping slugs between records cannot violate uq_administrative_locations_slug.
                existing.Slug = $"__tmp__{existing.Id}__{Guid.NewGuid():N}";
                slugUpdates.Add((existing, slug));
            }
            existing.Latitude = record.Lat!.Value;
            existing.Longitude = record.Lon!.Value;
            existing.Level = level;
            existing.ParentId = parentId;
            existing.IsActive = true;
            existing.SourceName = sourceName;
            existing.SourceVersion = sourceVersion;
            updated++;
        }

        if (slugUpdates.Count > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
            foreach (var (entity, targetSlug) in slugUpdates)
            {
                entity.Slug = targetSlug;
            }
        }

        if (pendingInserts.Count > 0)
        {
            _db.AdministrativeLocations.AddRange(pendingInserts);
        }

        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _logger.LogInformation(
            "Administrative locations import completed (Version={Version}, Total={Total}, Inserted={Inserted}, Updated={Updated}, Unchanged={Unchanged}, SkippedManual={SkippedManual}).",
            sourceVersion,
            orderedRecords.Count,
            inserted,
            updated,
            unchanged,
            skippedManuallyManaged);

        return new AdministrativeLocationImportResult(
            DatasetVersion: sourceVersion,
            SourceName: sourceName,
            TotalRead: orderedRecords.Count,
            Inserted: inserted,
            Updated: updated,
            SkippedManuallyManaged: skippedManuallyManaged,
            Unchanged: unchanged,
            GovernoratesCount: dataset.Data.Governorate!.Count,
            DistrictsCount: dataset.Data.District!.Count,
            ShiyakhasCount: dataset.Data.Shiyakha!.Count);
    }

    private string ResolveDatasetPath(string? overridePath)
    {
        var configured = string.IsNullOrWhiteSpace(overridePath) ? _options.DatasetPath : overridePath;
        if (Path.IsPathRooted(configured))
        {
            return configured;
        }

        var baseDirCandidate = Path.Combine(AppContext.BaseDirectory, configured);
        if (File.Exists(baseDirCandidate))
        {
            return baseDirCandidate;
        }

        return Path.GetFullPath(configured);
    }

    public static void ValidateDataset(AdministrativeLocationDataset dataset)
    {
        if (dataset.Meta is null)
        {
            throw new DomainValidationException("Dataset 'meta' section is missing.");
        }

        if (!string.Equals(dataset.Meta.Country, "eg", StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainValidationException($"Unexpected dataset country '{dataset.Meta.Country}'. Expected 'eg'.");
        }

        if (string.IsNullOrWhiteSpace(dataset.Meta.Version))
        {
            throw new DomainValidationException("Dataset 'meta.version' is required.");
        }

        if (string.IsNullOrWhiteSpace(dataset.Meta.Source?.Name))
        {
            throw new DomainValidationException("Dataset 'meta.source.name' is required.");
        }

        if (dataset.Data is null)
        {
            throw new DomainValidationException("Dataset 'data' section is missing.");
        }

        var governorates = dataset.Data.Governorate ?? throw new DomainValidationException("Dataset 'data.governorate' is missing.");
        var districts = dataset.Data.District ?? throw new DomainValidationException("Dataset 'data.district' is missing.");
        var shiyakhas = dataset.Data.Shiyakha ?? throw new DomainValidationException("Dataset 'data.shiyakha' is missing.");

        if (governorates.Count != ExpectedGovernorateCount)
        {
            throw new DomainValidationException(
                $"Expected {ExpectedGovernorateCount} governorates, but found {governorates.Count}.");
        }

        if (districts.Count != ExpectedDistrictCount)
        {
            throw new DomainValidationException(
                $"Expected {ExpectedDistrictCount} districts, but found {districts.Count}.");
        }

        if (shiyakhas.Count != ExpectedShiyakhaCount)
        {
            throw new DomainValidationException(
                $"Expected {ExpectedShiyakhaCount} shiyakhas, but found {shiyakhas.Count}.");
        }

        if (dataset.Meta.Stats is not null &&
            (dataset.Meta.Stats.Governorate != governorates.Count ||
             dataset.Meta.Stats.District != districts.Count ||
             dataset.Meta.Stats.Shiyakha != shiyakhas.Count))
        {
            throw new DomainValidationException("Dataset 'meta.stats' counts do not match actual record counts.");
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var seenSlugs = new HashSet<string>(StringComparer.Ordinal);
        var governorateIds = new HashSet<string>(StringComparer.Ordinal);
        var districtIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var g in governorates)
        {
            ValidateCommonFields(g, "governorate", seenIds, seenSlugs);
            if (!string.IsNullOrWhiteSpace(g.ParentId))
            {
                throw new DomainValidationException($"Governorate '{g.Id}' must not have a parent_id.");
            }
            governorateIds.Add(g.Id!.Trim().ToUpperInvariant());
        }

        foreach (var d in districts)
        {
            ValidateCommonFields(d, "district", seenIds, seenSlugs);
            if (string.IsNullOrWhiteSpace(d.ParentId))
            {
                throw new DomainValidationException($"District '{d.Id}' is missing required parent_id.");
            }

            var parentId = d.ParentId.Trim().ToUpperInvariant();
            if (!governorateIds.Contains(parentId))
            {
                throw new DomainValidationException(
                    $"District '{d.Id}' references unknown governorate parent_id '{d.ParentId}'.");
            }

            districtIds.Add(d.Id!.Trim().ToUpperInvariant());
        }

        foreach (var s in shiyakhas)
        {
            ValidateCommonFields(s, "shiyakha", seenIds, seenSlugs);
            if (string.IsNullOrWhiteSpace(s.ParentId))
            {
                throw new DomainValidationException($"Shiyakha '{s.Id}' is missing required parent_id.");
            }

            var parentId = s.ParentId.Trim().ToUpperInvariant();
            if (!districtIds.Contains(parentId))
            {
                throw new DomainValidationException(
                    $"Shiyakha '{s.Id}' references unknown district parent_id '{s.ParentId}'.");
            }
        }
    }

    private static void ValidateCommonFields(
        DatasetRecord record,
        string levelName,
        HashSet<string> seenIds,
        HashSet<string> seenSlugs)
    {
        if (string.IsNullOrWhiteSpace(record.Id))
        {
            throw new DomainValidationException($"A {levelName} record is missing required 'id'.");
        }

        var id = record.Id.Trim().ToUpperInvariant();
        if (id.Length > 32)
        {
            throw new DomainValidationException($"{levelName} id '{id}' exceeds maximum length of 32.");
        }

        if (!seenIds.Add(id))
        {
            throw new DomainValidationException($"Duplicate location id '{id}' detected in dataset.");
        }

        if (string.IsNullOrWhiteSpace(record.NameEn) || record.NameEn.Trim().Length > 200)
        {
            throw new DomainValidationException($"{levelName} '{id}' has missing or overly long 'name_en'.");
        }

        if (string.IsNullOrWhiteSpace(record.NameLocal) || record.NameLocal.Trim().Length > 200)
        {
            throw new DomainValidationException($"{levelName} '{id}' has missing or overly long 'name_local'.");
        }

        if (string.IsNullOrWhiteSpace(record.Slug) || record.Slug.Trim().Length > 200)
        {
            throw new DomainValidationException($"{levelName} '{id}' has missing or overly long 'slug'.");
        }

        var slug = record.Slug.Trim();
        if (!seenSlugs.Add(slug))
        {
            throw new DomainValidationException($"Duplicate slug '{slug}' detected for {levelName} '{id}'.");
        }

        if (!record.Lat.HasValue || double.IsNaN(record.Lat.Value) || double.IsInfinity(record.Lat.Value) ||
            record.Lat.Value < -90.0 || record.Lat.Value > 90.0)
        {
            throw new DomainValidationException($"{levelName} '{id}' has invalid latitude '{record.Lat}'.");
        }

        if (!record.Lon.HasValue || double.IsNaN(record.Lon.Value) || double.IsInfinity(record.Lon.Value) ||
            record.Lon.Value < -180.0 || record.Lon.Value > 180.0)
        {
            throw new DomainValidationException($"{levelName} '{id}' has invalid longitude '{record.Lon}'.");
        }
    }

    public sealed class AdministrativeLocationDataset
    {
        public DatasetMeta? Meta { get; set; }
        public DatasetData? Data { get; set; }
    }

    public sealed class DatasetMeta
    {
        public string? Country { get; set; }
        public string? Version { get; set; }
        public DatasetStats? Stats { get; set; }
        public DatasetSource? Source { get; set; }
    }

    public sealed class DatasetStats
    {
        public int Governorate { get; set; }
        public int District { get; set; }
        public int Shiyakha { get; set; }
    }

    public sealed class DatasetSource
    {
        public string? Name { get; set; }
        public string? Url { get; set; }
        public string? License { get; set; }
    }

    public sealed class DatasetData
    {
        public List<DatasetRecord>? Governorate { get; set; }
        public List<DatasetRecord>? District { get; set; }
        public List<DatasetRecord>? Shiyakha { get; set; }
    }

    public sealed class DatasetRecord
    {
        public string? Id { get; set; }

        [JsonPropertyName("name_en")]
        public string? NameEn { get; set; }

        [JsonPropertyName("name_local")]
        public string? NameLocal { get; set; }

        public string? Slug { get; set; }
        public double? Lat { get; set; }
        public double? Lon { get; set; }

        [JsonPropertyName("parent_id")]
        public string? ParentId { get; set; }
    }
}
