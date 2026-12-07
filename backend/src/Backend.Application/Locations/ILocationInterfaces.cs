namespace Backend.Application.Locations;

public interface ILocationService
{
    Task<PagedResult<AdministrativeLocationDto>> GetGovernoratesAsync(
        string? lang,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    Task<AdministrativeLocationDetailDto> GetGovernorateByIdAsync(
        string id,
        string? lang,
        CancellationToken cancellationToken = default);

    Task<PagedResult<AdministrativeLocationDto>> GetDistrictsByGovernorateAsync(
        string governorateId,
        string? lang,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    Task<AdministrativeLocationDetailDto> GetDistrictByIdAsync(
        string id,
        string? lang,
        CancellationToken cancellationToken = default);

    Task<PagedResult<AdministrativeLocationDto>> GetShiyakhasByDistrictAsync(
        string districtId,
        string? lang,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    Task<AdministrativeLocationDetailDto> GetShiyakhaByIdAsync(
        string id,
        string? lang,
        CancellationToken cancellationToken = default);

    Task<PagedResult<AdministrativeLocationDto>> GetChildrenAsync(
        string id,
        string? lang,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    Task<LocationHierarchyResponse> GetHierarchyAsync(
        string id,
        string? lang,
        CancellationToken cancellationToken = default);

    Task<PagedResult<AdministrativeLocationDto>> SearchAsync(
        string query,
        string? level,
        string? parentId,
        string? lang,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    Task<PagedResult<LocationTreeNodeDto>> GetTreeAsync(
        string? level,
        string? governorateId,
        string? lang,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    Task<LocationStatisticsResponse> GetStatisticsAsync(
        CancellationToken cancellationToken = default);
}

public interface IAdministrativeLocationImporter
{
    Task<AdministrativeLocationImportResult> ImportFromFileAsync(
        string? filePath = null,
        CancellationToken cancellationToken = default);

    Task<AdministrativeLocationImportResult> ImportFromStreamAsync(
        Stream jsonStream,
        CancellationToken cancellationToken = default);
}
