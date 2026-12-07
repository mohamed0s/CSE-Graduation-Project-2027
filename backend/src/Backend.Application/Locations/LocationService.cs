using Backend.Application.Common.Interfaces;
using Backend.Domain.Exceptions;
using Backend.Domain.Geography;
using Microsoft.EntityFrameworkCore;

namespace Backend.Application.Locations;

public sealed class LocationService : ILocationService
{
    private const int MaxPageSize = 100;
    private const int MaxSearchQueryLength = 200;

    private readonly IAppDbContext _db;

    public LocationService(IAppDbContext db)
    {
        _db = db;
    }

    public async Task<PagedResult<AdministrativeLocationDto>> GetGovernoratesAsync(
        string? lang,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var normalizedLang = NormalizeLanguage(lang);
        ValidatePagination(page, pageSize);

        var query = _db.AdministrativeLocations
            .AsNoTracking()
            .Where(l => l.IsActive && l.Level == AdministrativeLevel.GOVERNORATE);

        return await ExecutePagedQueryAsync(query, normalizedLang, page, pageSize, cancellationToken);
    }

    public Task<AdministrativeLocationDetailDto> GetGovernorateByIdAsync(
        string id,
        string? lang,
        CancellationToken cancellationToken = default) =>
        GetByIdAndLevelAsync(id, AdministrativeLevel.GOVERNORATE, "Governorate", lang, cancellationToken);

    public async Task<PagedResult<AdministrativeLocationDto>> GetDistrictsByGovernorateAsync(
        string governorateId,
        string? lang,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var normalizedLang = NormalizeLanguage(lang);
        ValidatePagination(page, pageSize);
        var normalizedId = ValidateAndNormalizeId(governorateId, "Governorate");

        var governorateExists = await _db.AdministrativeLocations
            .AsNoTracking()
            .AnyAsync(
                l => l.Id == normalizedId && l.IsActive && l.Level == AdministrativeLevel.GOVERNORATE,
                cancellationToken);

        if (!governorateExists)
        {
            throw new NotFoundException($"Governorate '{governorateId}' was not found.");
        }

        var query = _db.AdministrativeLocations
            .AsNoTracking()
            .Where(l => l.IsActive && l.Level == AdministrativeLevel.DISTRICT && l.ParentId == normalizedId);

        return await ExecutePagedQueryAsync(query, normalizedLang, page, pageSize, cancellationToken);
    }

    public Task<AdministrativeLocationDetailDto> GetDistrictByIdAsync(
        string id,
        string? lang,
        CancellationToken cancellationToken = default) =>
        GetByIdAndLevelAsync(id, AdministrativeLevel.DISTRICT, "District", lang, cancellationToken);

    public async Task<PagedResult<AdministrativeLocationDto>> GetShiyakhasByDistrictAsync(
        string districtId,
        string? lang,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var normalizedLang = NormalizeLanguage(lang);
        ValidatePagination(page, pageSize);
        var normalizedId = ValidateAndNormalizeId(districtId, "District");

        var districtExists = await _db.AdministrativeLocations
            .AsNoTracking()
            .AnyAsync(
                l => l.Id == normalizedId && l.IsActive && l.Level == AdministrativeLevel.DISTRICT,
                cancellationToken);

        if (!districtExists)
        {
            throw new NotFoundException($"District '{districtId}' was not found.");
        }

        var query = _db.AdministrativeLocations
            .AsNoTracking()
            .Where(l => l.IsActive && l.Level == AdministrativeLevel.SHIYAKHA && l.ParentId == normalizedId);

        return await ExecutePagedQueryAsync(query, normalizedLang, page, pageSize, cancellationToken);
    }

    public Task<AdministrativeLocationDetailDto> GetShiyakhaByIdAsync(
        string id,
        string? lang,
        CancellationToken cancellationToken = default) =>
        GetByIdAndLevelAsync(id, AdministrativeLevel.SHIYAKHA, "Shiyakha", lang, cancellationToken);

    public async Task<PagedResult<AdministrativeLocationDto>> GetChildrenAsync(
        string id,
        string? lang,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var normalizedLang = NormalizeLanguage(lang);
        ValidatePagination(page, pageSize);
        var normalizedId = ValidateAndNormalizeId(id, "Location");

        var exists = await _db.AdministrativeLocations
            .AsNoTracking()
            .AnyAsync(l => l.Id == normalizedId && l.IsActive, cancellationToken);

        if (!exists)
        {
            throw new NotFoundException($"Administrative location '{id}' was not found.");
        }

        var query = _db.AdministrativeLocations
            .AsNoTracking()
            .Where(l => l.IsActive && l.ParentId == normalizedId);

        return await ExecutePagedQueryAsync(query, normalizedLang, page, pageSize, cancellationToken);
    }

    public async Task<LocationHierarchyResponse> GetHierarchyAsync(
        string id,
        string? lang,
        CancellationToken cancellationToken = default)
    {
        var normalizedLang = NormalizeLanguage(lang);
        var normalizedId = ValidateAndNormalizeId(id, "Location");

        var chain = new List<LocationHierarchyNodeDto>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        string? currentId = normalizedId;

        while (!string.IsNullOrEmpty(currentId))
        {
            if (!visited.Add(currentId))
            {
                break;
            }

            var node = await _db.AdministrativeLocations
                .AsNoTracking()
                .Where(l => l.Id == currentId && l.IsActive)
                .Select(l => new
                {
                    l.Id,
                    l.NameEn,
                    l.NameLocal,
                    l.Slug,
                    l.Level,
                    l.ParentId
                })
                .SingleOrDefaultAsync(cancellationToken);

            if (node is null)
            {
                if (chain.Count == 0)
                {
                    throw new NotFoundException($"Administrative location '{id}' was not found.");
                }
                break;
            }

            chain.Add(new LocationHierarchyNodeDto(
                node.Id,
                SelectName(normalizedLang, node.NameEn, node.NameLocal),
                node.NameEn,
                node.NameLocal,
                node.Slug,
                node.Level.ToString().ToLowerInvariant(),
                node.ParentId));

            currentId = node.ParentId;
        }

        chain.Reverse();
        return new LocationHierarchyResponse(normalizedId, chain);
    }

    public async Task<PagedResult<AdministrativeLocationDto>> SearchAsync(
        string query,
        string? level,
        string? parentId,
        string? lang,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var normalizedLang = NormalizeLanguage(lang);
        ValidatePagination(page, pageSize);

        if (string.IsNullOrWhiteSpace(query))
        {
            throw new DomainValidationException("Search query 'q' must not be empty.", "INVALID_SEARCH_QUERY");
        }

        var trimmedQuery = query.Trim();
        if (trimmedQuery.Length > MaxSearchQueryLength)
        {
            throw new DomainValidationException(
                $"Search query 'q' must not exceed {MaxSearchQueryLength} characters.",
                "INVALID_SEARCH_QUERY");
        }

        var dbQuery = _db.SearchAdministrativeLocations(trimmedQuery);

        if (!string.IsNullOrWhiteSpace(level))
        {
            var parsedLevel = ParseLevel(level);
            dbQuery = dbQuery.Where(l => l.Level == parsedLevel);
        }

        if (!string.IsNullOrWhiteSpace(parentId))
        {
            var normalizedParentId = parentId.Trim().ToUpperInvariant();
            dbQuery = dbQuery.Where(l => l.ParentId == normalizedParentId);
        }

        return await ExecutePagedQueryAsync(dbQuery, normalizedLang, page, pageSize, cancellationToken);
    }

    public async Task<PagedResult<LocationTreeNodeDto>> GetTreeAsync(
        string? level,
        string? governorateId,
        string? lang,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var normalizedLang = NormalizeLanguage(lang);
        ValidatePagination(page, pageSize);

        var targetLevel = string.IsNullOrWhiteSpace(level)
            ? AdministrativeLevel.DISTRICT
            : ParseLevel(level);

        if (targetLevel == AdministrativeLevel.SHIYAKHA && string.IsNullOrWhiteSpace(governorateId))
        {
            throw new DomainValidationException(
                "Query parameter 'governorateId' is required when requesting tree with level 'shiyakha'.",
                "GOVERNORATE_ID_REQUIRED");
        }

        var govQuery = _db.AdministrativeLocations
            .AsNoTracking()
            .Where(l => l.IsActive && l.Level == AdministrativeLevel.GOVERNORATE);

        if (!string.IsNullOrWhiteSpace(governorateId))
        {
            var normalizedGovId = ValidateAndNormalizeId(governorateId, "Governorate");
            var govExists = await govQuery.AnyAsync(l => l.Id == normalizedGovId, cancellationToken);
            if (!govExists)
            {
                throw new NotFoundException($"Governorate '{governorateId}' was not found.");
            }

            govQuery = govQuery.Where(l => l.Id == normalizedGovId);
        }

        var totalCount = await govQuery.CountAsync(cancellationToken);
        var orderedGovs = normalizedLang == "ar"
            ? govQuery.OrderBy(l => l.NameLocal).ThenBy(l => l.Id)
            : govQuery.OrderBy(l => l.NameEn).ThenBy(l => l.Id);

        var govs = await orderedGovs
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(l => new
            {
                l.Id,
                l.NameEn,
                l.NameLocal,
                l.Slug,
                l.Latitude,
                l.Longitude,
                l.Level,
                l.ParentId
            })
            .ToListAsync(cancellationToken);

        var govIds = govs.Select(g => g.Id).ToList();

        var districtsByGov = new Dictionary<string, List<LocationTreeNodeDto>>(StringComparer.Ordinal);

        if (targetLevel >= AdministrativeLevel.DISTRICT && govIds.Count > 0)
        {
            var districts = await _db.AdministrativeLocations
                .AsNoTracking()
                .Where(d => d.IsActive && d.Level == AdministrativeLevel.DISTRICT && d.ParentId != null && govIds.Contains(d.ParentId))
                .OrderBy(d => normalizedLang == "ar" ? d.NameLocal : d.NameEn)
                .ThenBy(d => d.Id)
                .Select(d => new
                {
                    d.Id,
                    d.NameEn,
                    d.NameLocal,
                    d.Slug,
                    d.Latitude,
                    d.Longitude,
                    d.Level,
                    d.ParentId
                })
                .ToListAsync(cancellationToken);

            var shiyakhasByDistrict = new Dictionary<string, List<LocationTreeNodeDto>>(StringComparer.Ordinal);
            if (targetLevel == AdministrativeLevel.SHIYAKHA && districts.Count > 0)
            {
                var districtIds = districts.Select(d => d.Id).ToList();
                var shiyakhas = await _db.AdministrativeLocations
                    .AsNoTracking()
                    .Where(s => s.IsActive && s.Level == AdministrativeLevel.SHIYAKHA && s.ParentId != null && districtIds.Contains(s.ParentId))
                    .OrderBy(s => normalizedLang == "ar" ? s.NameLocal : s.NameEn)
                    .ThenBy(s => s.Id)
                    .Select(s => new
                    {
                        s.Id,
                        s.NameEn,
                        s.NameLocal,
                        s.Slug,
                        s.Latitude,
                        s.Longitude,
                        s.Level,
                        s.ParentId
                    })
                    .ToListAsync(cancellationToken);

                foreach (var s in shiyakhas)
                {
                    if (!shiyakhasByDistrict.TryGetValue(s.ParentId!, out var list))
                    {
                        list = new List<LocationTreeNodeDto>();
                        shiyakhasByDistrict[s.ParentId!] = list;
                    }

                    list.Add(new LocationTreeNodeDto(
                        s.Id,
                        SelectName(normalizedLang, s.NameEn, s.NameLocal),
                        s.NameEn,
                        s.NameLocal,
                        s.Slug,
                        s.Latitude,
                        s.Longitude,
                        "shiyakha",
                        s.ParentId,
                        Array.Empty<LocationTreeNodeDto>()));
                }
            }

            foreach (var d in districts)
            {
                if (!districtsByGov.TryGetValue(d.ParentId!, out var list))
                {
                    list = new List<LocationTreeNodeDto>();
                    districtsByGov[d.ParentId!] = list;
                }

                var children = shiyakhasByDistrict.TryGetValue(d.Id, out var shiyakhaChildren)
                    ? shiyakhaChildren
                    : (IReadOnlyList<LocationTreeNodeDto>)Array.Empty<LocationTreeNodeDto>();

                list.Add(new LocationTreeNodeDto(
                    d.Id,
                    SelectName(normalizedLang, d.NameEn, d.NameLocal),
                    d.NameEn,
                    d.NameLocal,
                    d.Slug,
                    d.Latitude,
                    d.Longitude,
                    "district",
                    d.ParentId,
                    children));
            }
        }

        var items = govs.Select(g => new LocationTreeNodeDto(
            g.Id,
            SelectName(normalizedLang, g.NameEn, g.NameLocal),
            g.NameEn,
            g.NameLocal,
            g.Slug,
            g.Latitude,
            g.Longitude,
            "governorate",
            g.ParentId,
            districtsByGov.TryGetValue(g.Id, out var distChildren)
                ? distChildren
                : Array.Empty<LocationTreeNodeDto>()))
            .ToList();

        var totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)pageSize);
        return new PagedResult<LocationTreeNodeDto>(items, page, pageSize, totalCount, totalPages);
    }

    public async Task<LocationStatisticsResponse> GetStatisticsAsync(
        CancellationToken cancellationToken = default)
    {
        var counts = await _db.AdministrativeLocations
            .AsNoTracking()
            .GroupBy(l => new { l.Level, l.IsActive })
            .Select(g => new { g.Key.Level, g.Key.IsActive, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var govs = counts.Where(c => c.Level == AdministrativeLevel.GOVERNORATE).Sum(c => c.Count);
        var dists = counts.Where(c => c.Level == AdministrativeLevel.DISTRICT).Sum(c => c.Count);
        var shiy = counts.Where(c => c.Level == AdministrativeLevel.SHIYAKHA).Sum(c => c.Count);
        var total = govs + dists + shiy;
        var active = counts.Where(c => c.IsActive).Sum(c => c.Count);

        var latestSource = await _db.AdministrativeLocations
            .AsNoTracking()
            .Select(l => new { l.SourceName, l.SourceVersion })
            .FirstOrDefaultAsync(cancellationToken);

        return new LocationStatisticsResponse(
            Country: "eg",
            CountryNameEn: "Egypt",
            CountryNameLocal: "مصر",
            SourceName: latestSource?.SourceName ?? "OCHA COD-AB (HDX)",
            SourceUrl: "https://data.humdata.org/dataset/cod-ab-egy",
            License: "CC BY-IGO",
            Version: latestSource?.SourceVersion ?? "1.0.0",
            TotalLocations: total,
            GovernoratesCount: govs,
            DistrictsCount: dists,
            ShiyakhasCount: shiy,
            ActiveLocationsCount: active);
    }

    private async Task<AdministrativeLocationDetailDto> GetByIdAndLevelAsync(
        string id,
        AdministrativeLevel expectedLevel,
        string levelDisplayName,
        string? lang,
        CancellationToken cancellationToken)
    {
        var normalizedLang = NormalizeLanguage(lang);
        var normalizedId = ValidateAndNormalizeId(id, levelDisplayName);

        var item = await _db.AdministrativeLocations
            .AsNoTracking()
            .Where(l => l.Id == normalizedId && l.IsActive && l.Level == expectedLevel)
            .Select(l => new
            {
                l.Id,
                l.NameEn,
                l.NameLocal,
                l.Slug,
                l.Latitude,
                l.Longitude,
                l.Level,
                l.ParentId,
                ParentNameEn = l.Parent != null ? l.Parent.NameEn : null,
                ParentNameLocal = l.Parent != null ? l.Parent.NameLocal : null,
                l.IsActive,
                l.SourceName,
                l.SourceVersion,
                ChildrenCount = l.Children.Count(c => c.IsActive)
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (item is null)
        {
            throw new NotFoundException($"{levelDisplayName} '{id}' was not found.");
        }

        var parentName = item.ParentNameEn is null && item.ParentNameLocal is null
            ? null
            : SelectName(normalizedLang, item.ParentNameEn!, item.ParentNameLocal!);

        return new AdministrativeLocationDetailDto(
            item.Id,
            SelectName(normalizedLang, item.NameEn, item.NameLocal),
            item.NameEn,
            item.NameLocal,
            item.Slug,
            item.Latitude,
            item.Longitude,
            item.Level.ToString().ToLowerInvariant(),
            item.ParentId,
            parentName,
            item.ParentNameEn,
            item.ParentNameLocal,
            item.IsActive,
            item.SourceName,
            item.SourceVersion,
            item.ChildrenCount);
    }

    private static async Task<PagedResult<AdministrativeLocationDto>> ExecutePagedQueryAsync(
        IQueryable<AdministrativeLocation> query,
        string normalizedLang,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var totalCount = await query.CountAsync(cancellationToken);
        var ordered = normalizedLang == "ar"
            ? query.OrderBy(l => l.NameLocal).ThenBy(l => l.Id)
            : query.OrderBy(l => l.NameEn).ThenBy(l => l.Id);

        var rows = await ordered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(l => new
            {
                l.Id,
                l.NameEn,
                l.NameLocal,
                l.Slug,
                l.Latitude,
                l.Longitude,
                l.Level,
                l.ParentId
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(l => new AdministrativeLocationDto(
            l.Id,
            SelectName(normalizedLang, l.NameEn, l.NameLocal),
            l.NameEn,
            l.NameLocal,
            l.Slug,
            l.Latitude,
            l.Longitude,
            l.Level.ToString().ToLowerInvariant(),
            l.ParentId)).ToList();

        var totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)pageSize);
        return new PagedResult<AdministrativeLocationDto>(items, page, pageSize, totalCount, totalPages);
    }

    private static string NormalizeLanguage(string? lang)
    {
        if (string.IsNullOrWhiteSpace(lang))
        {
            return "ar";
        }

        var trimmed = lang.Trim().ToLowerInvariant();
        if (trimmed is "ar" or "en")
        {
            return trimmed;
        }

        throw new DomainValidationException("Query parameter 'lang' must be 'ar' or 'en'.", "INVALID_LANGUAGE");
    }

    private static void ValidatePagination(int page, int pageSize)
    {
        if (page < 1)
        {
            throw new DomainValidationException("Query parameter 'page' must be at least 1.", "INVALID_PAGINATION");
        }

        if (pageSize < 1 || pageSize > MaxPageSize)
        {
            throw new DomainValidationException(
                $"Query parameter 'pageSize' must be between 1 and {MaxPageSize}.",
                "INVALID_PAGINATION");
        }
    }

    private static string ValidateAndNormalizeId(string id, string entityLabel)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Trim().Length > 32)
        {
            throw new DomainValidationException($"{entityLabel} id is invalid.", "INVALID_LOCATION_ID");
        }

        return id.Trim().ToUpperInvariant();
    }

    private static AdministrativeLevel ParseLevel(string level)
    {
        return level.Trim().ToLowerInvariant() switch
        {
            "governorate" => AdministrativeLevel.GOVERNORATE,
            "district" => AdministrativeLevel.DISTRICT,
            "shiyakha" => AdministrativeLevel.SHIYAKHA,
            _ => throw new DomainValidationException(
                "Invalid administrative level. Allowed values: governorate, district, shiyakha.",
                "INVALID_LEVEL")
        };
    }

    private static string SelectName(string normalizedLang, string nameEn, string nameLocal) =>
        normalizedLang == "en" ? nameEn : nameLocal;
}
