using Backend.Application.Locations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Api.Controllers;

/// <summary>
/// Read-only Egyptian Administrative Locations API (`/api/v1/locations`) sourced from OCHA COD-AB (HDX).
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/v1/locations")]
[Produces("application/json", "application/problem+json")]
[ResponseCache(Duration = 3600, Location = ResponseCacheLocation.Any, VaryByQueryKeys = ["*"])]
public sealed class LocationsController : ControllerBase
{
    private readonly ILocationService _locationService;

    public LocationsController(ILocationService locationService)
    {
        _locationService = locationService;
    }

    /// <summary>
    /// List all Egyptian governorates.
    /// </summary>
    /// <param name="lang">Preferred display language for the `name` field (`ar` default, or `en`). Both `nameEn` and `nameLocal` are always returned.</param>
    /// <param name="page">1-based page number (default 1).</param>
    /// <param name="pageSize">Items per page (1-100, default 20).</param>
    /// <param name="cancellationToken">Request cancellation token.</param>
    /// <response code="200">Paginated list of governorates.</response>
    /// <response code="400">Invalid `lang`, `page`, or `pageSize` parameter.</response>
    [HttpGet("governorates")]
    [ProducesResponseType(typeof(PagedResult<AdministrativeLocationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<AdministrativeLocationDto>>> GetGovernorates(
        [FromQuery] string? lang = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await _locationService.GetGovernoratesAsync(lang, page, pageSize, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Get details for a single governorate by its source ID (e.g. `EG01`).
    /// </summary>
    /// <response code="200">Governorate details.</response>
    /// <response code="400">Invalid ID or `lang` parameter.</response>
    /// <response code="404">Governorate not found.</response>
    [HttpGet("governorates/{id}")]
    [ProducesResponseType(typeof(AdministrativeLocationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdministrativeLocationDetailDto>> GetGovernorateById(
        [FromRoute] string id,
        [FromQuery] string? lang = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _locationService.GetGovernorateByIdAsync(id, lang, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// List districts belonging to a governorate.
    /// </summary>
    /// <response code="200">Paginated list of districts in the specified governorate.</response>
    /// <response code="400">Invalid governorate ID, `lang`, or pagination parameter.</response>
    /// <response code="404">Governorate not found.</response>
    [HttpGet("governorates/{id}/districts")]
    [ProducesResponseType(typeof(PagedResult<AdministrativeLocationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<AdministrativeLocationDto>>> GetDistrictsByGovernorate(
        [FromRoute] string id,
        [FromQuery] string? lang = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await _locationService.GetDistrictsByGovernorateAsync(id, lang, page, pageSize, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Get details for a single district by its source ID (e.g. `EG1309`).
    /// </summary>
    /// <response code="200">District details.</response>
    /// <response code="400">Invalid ID or `lang` parameter.</response>
    /// <response code="404">District not found.</response>
    [HttpGet("districts/{id}")]
    [ProducesResponseType(typeof(AdministrativeLocationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdministrativeLocationDetailDto>> GetDistrictById(
        [FromRoute] string id,
        [FromQuery] string? lang = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _locationService.GetDistrictByIdAsync(id, lang, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// List shiyakhas belonging to a district.
    /// </summary>
    /// <response code="200">Paginated list of shiyakhas in the specified district.</response>
    /// <response code="400">Invalid district ID, `lang`, or pagination parameter.</response>
    /// <response code="404">District not found.</response>
    [HttpGet("districts/{id}/shiyakhas")]
    [ProducesResponseType(typeof(PagedResult<AdministrativeLocationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<AdministrativeLocationDto>>> GetShiyakhasByDistrict(
        [FromRoute] string id,
        [FromQuery] string? lang = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await _locationService.GetShiyakhasByDistrictAsync(id, lang, page, pageSize, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Get details for a single shiyakha by its source ID (e.g. `EG120918`).
    /// </summary>
    /// <response code="200">Shiyakha details.</response>
    /// <response code="400">Invalid ID or `lang` parameter.</response>
    /// <response code="404">Shiyakha not found.</response>
    [HttpGet("shiyakhas/{id}")]
    [ProducesResponseType(typeof(AdministrativeLocationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdministrativeLocationDetailDto>> GetShiyakhaById(
        [FromRoute] string id,
        [FromQuery] string? lang = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _locationService.GetShiyakhaByIdAsync(id, lang, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Get immediate child locations of any administrative location.
    /// </summary>
    /// <response code="200">Paginated list of immediate children (empty for shiyakhas).</response>
    /// <response code="400">Invalid ID, `lang`, or pagination parameter.</response>
    /// <response code="404">Location not found.</response>
    [HttpGet("{id}/children")]
    [ProducesResponseType(typeof(PagedResult<AdministrativeLocationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<AdministrativeLocationDto>>> GetChildren(
        [FromRoute] string id,
        [FromQuery] string? lang = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await _locationService.GetChildrenAsync(id, lang, page, pageSize, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Get the full ancestry path from Governorate down to the requested location.
    /// </summary>
    /// <response code="200">Ordered ancestry path starting at the governorate.</response>
    /// <response code="400">Invalid ID or `lang` parameter.</response>
    /// <response code="404">Location not found.</response>
    [HttpGet("{id}/hierarchy")]
    [ProducesResponseType(typeof(LocationHierarchyResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<LocationHierarchyResponse>> GetHierarchy(
        [FromRoute] string id,
        [FromQuery] string? lang = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _locationService.GetHierarchyAsync(id, lang, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Search administrative locations across Arabic (`nameLocal`) and English (`nameEn`) names.
    /// </summary>
    /// <param name="q">Required search query (non-empty).</param>
    /// <param name="level">Optional level filter: `governorate`, `district`, or `shiyakha`.</param>
    /// <param name="parentId">Optional parent location ID filter.</param>
    /// <param name="lang">Preferred display language (`ar` default, or `en`).</param>
    /// <param name="page">1-based page number (default 1).</param>
    /// <param name="pageSize">Items per page (1-100, default 20).</param>
    /// <param name="cancellationToken">Request cancellation token.</param>
    /// <response code="200">Paginated matching locations.</response>
    /// <response code="400">Empty/invalid query, level, language, or pagination parameters.</response>
    [HttpGet("search")]
    [ProducesResponseType(typeof(PagedResult<AdministrativeLocationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<AdministrativeLocationDto>>> Search(
        [FromQuery] string q = "",
        [FromQuery] string? level = null,
        [FromQuery] string? parentId = null,
        [FromQuery] string? lang = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await _locationService.SearchAsync(q, level, parentId, lang, page, pageSize, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Get a paginated hierarchical tree of Egyptian administrative locations.
    /// </summary>
    /// <remarks>
    /// Defaults to `level=district` (paginated governorates with their districts).
    /// Requesting `level=shiyakha` requires `governorateId` to prevent returning the entire 6,108-node dataset in a single response.
    /// </remarks>
    /// <response code="200">Paginated hierarchical tree.</response>
    /// <response code="400">Invalid parameters or missing `governorateId` when `level=shiyakha`.</response>
    /// <response code="404">Specified `governorateId` not found.</response>
    [HttpGet("tree")]
    [ProducesResponseType(typeof(PagedResult<LocationTreeNodeDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<LocationTreeNodeDto>>> GetTree(
        [FromQuery] string? level = null,
        [FromQuery] string? governorateId = null,
        [FromQuery] string? lang = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await _locationService.GetTreeAsync(level, governorateId, lang, page, pageSize, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Get administrative location counts by level and OCHA COD-AB dataset attribution metadata.
    /// </summary>
    /// <response code="200">Counts and source metadata.</response>
    [HttpGet("statistics")]
    [ProducesResponseType(typeof(LocationStatisticsResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<LocationStatisticsResponse>> GetStatistics(
        CancellationToken cancellationToken = default)
    {
        var result = await _locationService.GetStatisticsAsync(cancellationToken);
        return Ok(result);
    }
}
