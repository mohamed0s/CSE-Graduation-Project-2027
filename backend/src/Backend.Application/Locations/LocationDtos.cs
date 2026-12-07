namespace Backend.Application.Locations;

public sealed record PagedResult<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages);

public sealed record AdministrativeLocationDto(
    string Id,
    string Name,
    string NameEn,
    string NameLocal,
    string Slug,
    double Latitude,
    double Longitude,
    string Level,
    string? ParentId);

public sealed record AdministrativeLocationDetailDto(
    string Id,
    string Name,
    string NameEn,
    string NameLocal,
    string Slug,
    double Latitude,
    double Longitude,
    string Level,
    string? ParentId,
    string? ParentName,
    string? ParentNameEn,
    string? ParentNameLocal,
    bool IsActive,
    string SourceName,
    string SourceVersion,
    int ChildrenCount);

public sealed record LocationHierarchyNodeDto(
    string Id,
    string Name,
    string NameEn,
    string NameLocal,
    string Slug,
    string Level,
    string? ParentId);

public sealed record LocationHierarchyResponse(
    string LocationId,
    IReadOnlyList<LocationHierarchyNodeDto> Path);

public sealed record LocationTreeNodeDto(
    string Id,
    string Name,
    string NameEn,
    string NameLocal,
    string Slug,
    double Latitude,
    double Longitude,
    string Level,
    string? ParentId,
    IReadOnlyList<LocationTreeNodeDto> Children);

public sealed record LocationStatisticsResponse(
    string Country,
    string CountryNameEn,
    string CountryNameLocal,
    string SourceName,
    string SourceUrl,
    string License,
    string Version,
    int TotalLocations,
    int GovernoratesCount,
    int DistrictsCount,
    int ShiyakhasCount,
    int ActiveLocationsCount);

public sealed record AdministrativeLocationImportResult(
    string DatasetVersion,
    string SourceName,
    int TotalRead,
    int Inserted,
    int Updated,
    int SkippedManuallyManaged,
    int Unchanged,
    int GovernoratesCount,
    int DistrictsCount,
    int ShiyakhasCount);
