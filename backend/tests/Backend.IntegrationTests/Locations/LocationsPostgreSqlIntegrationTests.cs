using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Backend.Application.Locations;
using Backend.Infrastructure.Data;
using Backend.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace Backend.IntegrationTests.Locations;

public class LocationsPostgreSqlIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgis/postgis:16-3.4")
        .WithDatabase("finda_locations_test")
        .WithUsername("finda_test")
        .WithPassword("finda_test_pw")
        .Build();

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("ConnectionStrings:Default", _postgres.GetConnectionString());
                builder.UseSetting("Jwt:Secret", "integration_test_jwt_secret_at_least_32_chars");
                builder.UseSetting("Jwt:Issuer", "finda-api");
                builder.UseSetting("Jwt:Audience", "finda-clients");
                builder.UseSetting("Otp:Secret", "integration_test_otp_secret_at_least_32_chars");
            });

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync();

        var importer = scope.ServiceProvider.GetRequiredService<IAdministrativeLocationImporter>();
        var firstImport = await importer.ImportFromFileAsync();
        Assert.Equal(6108, firstImport.Inserted);
        Assert.Equal(27, firstImport.GovernoratesCount);
        Assert.Equal(365, firstImport.DistrictsCount);
        Assert.Equal(5716, firstImport.ShiyakhasCount);

        _client = _factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }

    [Fact]
    public async Task Importer_ShouldBeIdempotent_AndRespectManuallyManagedRecords()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var importer = scope.ServiceProvider.GetRequiredService<IAdministrativeLocationImporter>();

        var secondImport = await importer.ImportFromFileAsync();
        Assert.Equal(0, secondImport.Inserted);
        Assert.Equal(0, secondImport.Updated);
        Assert.Equal(6108, secondImport.Unchanged);
        Assert.Equal(6108, await db.AdministrativeLocations.CountAsync());

        // Mark one record as manually managed and verify re-import does not overwrite it.
        var cairo = await db.AdministrativeLocations.SingleAsync(l => l.Id == "EG01");
        var originalName = cairo.NameEn;
        cairo.NameEn = "Cairo Custom";
        cairo.IsManuallyManaged = true;
        await db.SaveChangesAsync();

        var thirdImport = await importer.ImportFromFileAsync();
        Assert.Equal(1, thirdImport.SkippedManuallyManaged);

        var reloaded = await db.AdministrativeLocations.AsNoTracking().SingleAsync(l => l.Id == "EG01");
        Assert.Equal("Cairo Custom", reloaded.NameEn);

        // Restore original state so other tests see clean data.
        var toRestore = await db.AdministrativeLocations.SingleAsync(l => l.Id == "EG01");
        toRestore.NameEn = originalName;
        toRestore.IsManuallyManaged = false;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Importer_ShouldUpdateNonManualRecord_SwapSlugsSafely_AndHandleConcurrentRuns()
    {
        var datasetPath = Path.Combine(AppContext.BaseDirectory, "Data", "egypt-administrative-divisions.json");
        var originalJson = await File.ReadAllTextAsync(datasetPath);
        var dataset = JsonSerializer.Deserialize<AdministrativeLocationImporter.AdministrativeLocationDataset>(
            originalJson,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        // 1. Update a non-manual record + swap slugs between two governorates
        var gov0 = dataset.Data!.Governorate![0];
        var gov1 = dataset.Data.Governorate[1];
        var origGov0NameEn = gov0.NameEn!;
        var origGov0Slug = gov0.Slug!;
        var origGov1Slug = gov1.Slug!;

        gov0.NameEn = $"{origGov0NameEn} Updated";
        gov0.Slug = origGov1Slug;
        gov1.Slug = origGov0Slug;

        var modifiedJson = JsonSerializer.Serialize(dataset);
        using (var scope = _factory.Services.CreateScope())
        {
            var importer = scope.ServiceProvider.GetRequiredService<IAdministrativeLocationImporter>();
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(modifiedJson));
            var updateResult = await importer.ImportFromStreamAsync(stream);
            Assert.Equal(2, updateResult.Updated);
            Assert.Equal(0, updateResult.Inserted);

            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var reloaded0 = await db.AdministrativeLocations.AsNoTracking().SingleAsync(l => l.Id == gov0.Id);
            var reloaded1 = await db.AdministrativeLocations.AsNoTracking().SingleAsync(l => l.Id == gov1.Id);
            Assert.Equal($"{origGov0NameEn} Updated", reloaded0.NameEn);
            Assert.Equal(origGov1Slug, reloaded0.Slug);
            Assert.Equal(origGov0Slug, reloaded1.Slug);
        }

        // 2. Concurrent importer runs restoring original dataset should not throw duplicate-key/unique errors
        var tasks = Enumerable.Range(0, 2).Select(async _ =>
        {
            using var scope = _factory.Services.CreateScope();
            var importer = scope.ServiceProvider.GetRequiredService<IAdministrativeLocationImporter>();
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(originalJson));
            return await importer.ImportFromStreamAsync(stream);
        });

        var results = await Task.WhenAll(tasks);
        Assert.Equal(2, results.Sum(r => r.Updated));
        Assert.All(results, r => Assert.Equal(0, r.Inserted));

        using (var verifyScope = _factory.Services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(6108, await db.AdministrativeLocations.CountAsync());
        }
    }

    [Fact]
    public async Task Governorates_Districts_Shiyakhas_And_Children_ShouldReturnExpectedHierarchy()
    {
        // 1. Governorates list (paginated, default ar, explicit en)
        var govsAr = await _client.GetFromJsonAsync<PagedResult<AdministrativeLocationDto>>(
            "/api/v1/locations/governorates?page=1&pageSize=30");
        Assert.NotNull(govsAr);
        Assert.Equal(27, govsAr!.TotalCount);
        Assert.Equal(27, govsAr.Items.Count);
        Assert.All(govsAr.Items, g =>
        {
            Assert.False(string.IsNullOrWhiteSpace(g.NameEn));
            Assert.False(string.IsNullOrWhiteSpace(g.NameLocal));
            Assert.Equal(g.NameLocal, g.Name);
            Assert.Equal("governorate", g.Level);
            Assert.Null(g.ParentId);
        });

        var govsEn = await _client.GetFromJsonAsync<PagedResult<AdministrativeLocationDto>>(
            "/api/v1/locations/governorates?lang=en&page=1&pageSize=10");
        Assert.NotNull(govsEn);
        Assert.Equal(10, govsEn!.Items.Count);
        Assert.Equal(3, govsEn.TotalPages);
        Assert.All(govsEn.Items, g => Assert.Equal(g.NameEn, g.Name));

        // 2. Governorate details
        var firstGov = govsEn.Items[0];
        var govDetail = await _client.GetFromJsonAsync<AdministrativeLocationDetailDto>(
            $"/api/v1/locations/governorates/{firstGov.Id}?lang=en");
        Assert.NotNull(govDetail);
        Assert.Equal(firstGov.Id, govDetail!.Id);
        Assert.True(govDetail.ChildrenCount > 0);

        // 3. Districts by governorate
        var districts = await _client.GetFromJsonAsync<PagedResult<AdministrativeLocationDto>>(
            $"/api/v1/locations/governorates/{firstGov.Id}/districts?page=1&pageSize=100");
        Assert.NotNull(districts);
        Assert.True(districts!.TotalCount > 0);
        Assert.All(districts.Items, d =>
        {
            Assert.Equal("district", d.Level);
            Assert.Equal(firstGov.Id, d.ParentId);
        });

        // 4. District details & shiyakhas
        var district = districts.Items[0];
        var districtDetail = await _client.GetFromJsonAsync<AdministrativeLocationDetailDto>(
            $"/api/v1/locations/districts/{district.Id}");
        Assert.NotNull(districtDetail);
        Assert.Equal(firstGov.Id, districtDetail!.ParentId);
        Assert.Equal(firstGov.NameEn, districtDetail.ParentNameEn);

        var shiyakhas = await _client.GetFromJsonAsync<PagedResult<AdministrativeLocationDto>>(
            $"/api/v1/locations/districts/{district.Id}/shiyakhas?page=1&pageSize=100");
        Assert.NotNull(shiyakhas);
        Assert.True(shiyakhas!.TotalCount > 0);
        Assert.All(shiyakhas.Items, s =>
        {
            Assert.Equal("shiyakha", s.Level);
            Assert.Equal(district.Id, s.ParentId);
        });

        // 5. Shiyakha details
        var shiyakha = shiyakhas.Items[0];
        var shiyakhaDetail = await _client.GetFromJsonAsync<AdministrativeLocationDetailDto>(
            $"/api/v1/locations/shiyakhas/{shiyakha.Id}");
        Assert.NotNull(shiyakhaDetail);
        Assert.Equal(0, shiyakhaDetail!.ChildrenCount);

        // 6. Children endpoint
        var children = await _client.GetFromJsonAsync<PagedResult<AdministrativeLocationDto>>(
            $"/api/v1/locations/{firstGov.Id}/children?page=1&pageSize=100");
        Assert.NotNull(children);
        Assert.Equal(districts.TotalCount, children!.TotalCount);

        // 7. Hierarchy endpoint (Governorate -> District -> Shiyakha)
        var hierarchy = await _client.GetFromJsonAsync<LocationHierarchyResponse>(
            $"/api/v1/locations/{shiyakha.Id}/hierarchy?lang=en");
        Assert.NotNull(hierarchy);
        Assert.Equal(3, hierarchy!.Path.Count);
        Assert.Equal(firstGov.Id, hierarchy.Path[0].Id);
        Assert.Equal("governorate", hierarchy.Path[0].Level);
        Assert.Equal(district.Id, hierarchy.Path[1].Id);
        Assert.Equal("district", hierarchy.Path[1].Level);
        Assert.Equal(shiyakha.Id, hierarchy.Path[2].Id);
        Assert.Equal("shiyakha", hierarchy.Path[2].Level);
    }

    [Fact]
    public async Task Search_Tree_Statistics_And_ErrorResponses_ShouldBehaveCorrectly()
    {
        // Case-insensitive English search
        var enSearch = await _client.GetFromJsonAsync<PagedResult<AdministrativeLocationDto>>(
            "/api/v1/locations/search?q=alexandria&lang=en");
        Assert.NotNull(enSearch);
        Assert.Contains(enSearch!.Items, x => x.Id == "EG02");

        // Arabic search
        var arSearch = await _client.GetFromJsonAsync<PagedResult<AdministrativeLocationDto>>(
            $"/api/v1/locations/search?q={Uri.EscapeDataString("الاسكندرية")}");
        Assert.NotNull(arSearch);
        Assert.Contains(arSearch!.Items, x => x.Id == "EG02");

        // Empty search -> 400 ProblemDetails
        var emptySearchResp = await _client.GetAsync("/api/v1/locations/search?q=");
        Assert.Equal(HttpStatusCode.BadRequest, emptySearchResp.StatusCode);
        Assert.Equal("application/problem+json", emptySearchResp.Content.Headers.ContentType?.MediaType);

        // Missing IDs -> 404 ProblemDetails
        var missingGov = await _client.GetAsync("/api/v1/locations/governorates/EG9999");
        Assert.Equal(HttpStatusCode.NotFound, missingGov.StatusCode);

        var missingDist = await _client.GetAsync("/api/v1/locations/districts/EG999999");
        Assert.Equal(HttpStatusCode.NotFound, missingDist.StatusCode);

        var missingShiy = await _client.GetAsync("/api/v1/locations/shiyakhas/EG99999999");
        Assert.Equal(HttpStatusCode.NotFound, missingShiy.StatusCode);

        var missingHierarchy = await _client.GetAsync("/api/v1/locations/EG9999/hierarchy");
        Assert.Equal(HttpStatusCode.NotFound, missingHierarchy.StatusCode);

        // Invalid query params -> 400
        var invalidPage = await _client.GetAsync("/api/v1/locations/governorates?page=0");
        Assert.Equal(HttpStatusCode.BadRequest, invalidPage.StatusCode);

        var invalidPageSize = await _client.GetAsync("/api/v1/locations/governorates?pageSize=101");
        Assert.Equal(HttpStatusCode.BadRequest, invalidPageSize.StatusCode);

        var invalidLang = await _client.GetAsync("/api/v1/locations/governorates?lang=fr");
        Assert.Equal(HttpStatusCode.BadRequest, invalidLang.StatusCode);

        // Tree endpoint: default district level paginated
        var tree = await _client.GetFromJsonAsync<PagedResult<LocationTreeNodeDto>>(
            "/api/v1/locations/tree?page=1&pageSize=5&lang=en");
        Assert.NotNull(tree);
        Assert.Equal(5, tree!.Items.Count);
        Assert.Equal(27, tree.TotalCount);
        Assert.All(tree.Items, g => Assert.True(g.Children.Count > 0));

        // Tree with level=shiyakha without governorateId -> 400
        var treeNoGov = await _client.GetAsync("/api/v1/locations/tree?level=shiyakha");
        Assert.Equal(HttpStatusCode.BadRequest, treeNoGov.StatusCode);

        // Tree with level=shiyakha & governorateId=EG02 -> 200 with 3 levels
        var treeWithGov = await _client.GetFromJsonAsync<PagedResult<LocationTreeNodeDto>>(
            "/api/v1/locations/tree?level=shiyakha&governorateId=EG02");
        Assert.NotNull(treeWithGov);
        Assert.Single(treeWithGov!.Items);
        Assert.True(treeWithGov.Items[0].Children.Count > 0);
        Assert.Contains(treeWithGov.Items[0].Children, d => d.Children.Count > 0);

        // Statistics endpoint
        var stats = await _client.GetFromJsonAsync<LocationStatisticsResponse>("/api/v1/locations/statistics");
        Assert.NotNull(stats);
        Assert.Equal(6108, stats!.TotalLocations);
        Assert.Equal(27, stats.GovernoratesCount);
        Assert.Equal(365, stats.DistrictsCount);
        Assert.Equal(5716, stats.ShiyakhasCount);
        Assert.Equal(6108, stats.ActiveLocationsCount);
        Assert.Equal("OCHA COD-AB (HDX)", stats.SourceName);
        Assert.Equal("CC BY-IGO", stats.License);
    }

    [Fact]
    public async Task SearchNormalization_ResponseCaching_LevelMismatch_TreeAndHierarchyEdgeCases_ShouldBehaveCorrectly()
    {
        // 1. Arabic search normalization: hamza variants, diacritics, and teh marbuta
        var hamzaSearch = await _client.GetFromJsonAsync<PagedResult<AdministrativeLocationDto>>(
            $"/api/v1/locations/search?q={Uri.EscapeDataString("الإسكندرية")}");
        Assert.Contains(hamzaSearch!.Items, x => x.Id == "EG02");

        var diacriticsSearch = await _client.GetFromJsonAsync<PagedResult<AdministrativeLocationDto>>(
            $"/api/v1/locations/search?q={Uri.EscapeDataString("الإِسْكَنْدَرِيَّة")}");
        Assert.Contains(diacriticsSearch!.Items, x => x.Id == "EG02");

        var noHamzaAswan = await _client.GetFromJsonAsync<PagedResult<AdministrativeLocationDto>>(
            $"/api/v1/locations/search?q={Uri.EscapeDataString("اسوان")}&level=governorate");
        Assert.Contains(noHamzaAswan!.Items, x => x.Id == "EG28");

        var gizaVariant = await _client.GetFromJsonAsync<PagedResult<AdministrativeLocationDto>>(
            $"/api/v1/locations/search?q={Uri.EscapeDataString("الجيزه")}&level=governorate");
        Assert.Contains(gizaVariant!.Items, x => x.Id == "EG21");

        // 2. Search combining level + parentId
        var combinedSearch = await _client.GetFromJsonAsync<PagedResult<AdministrativeLocationDto>>(
            "/api/v1/locations/search?q=10&level=district&parentId=EG13&lang=en");
        Assert.NotNull(combinedSearch);
        Assert.Contains(combinedSearch!.Items, x => x.Id == "EG1309");
        Assert.All(combinedSearch.Items, x =>
        {
            Assert.Equal("district", x.Level);
            Assert.Equal("EG13", x.ParentId);
        });

        // 3. Response caching distinguishes lang=ar from lang=en
        var arResp = await _client.GetAsync("/api/v1/locations/governorates?lang=ar&page=1&pageSize=5");
        Assert.Equal(HttpStatusCode.OK, arResp.StatusCode);
        Assert.NotNull(arResp.Headers.CacheControl);
        Assert.True(arResp.Headers.CacheControl!.Public);
        Assert.Equal(TimeSpan.FromSeconds(3600), arResp.Headers.CacheControl.MaxAge);
        var arPayload = await arResp.Content.ReadFromJsonAsync<PagedResult<AdministrativeLocationDto>>();
        Assert.All(arPayload!.Items, g => Assert.Equal(g.NameLocal, g.Name));

        var enResp = await _client.GetAsync("/api/v1/locations/governorates?lang=en&page=1&pageSize=5");
        Assert.Equal(HttpStatusCode.OK, enResp.StatusCode);
        Assert.True(enResp.Headers.CacheControl!.Public);
        var enPayload = await enResp.Content.ReadFromJsonAsync<PagedResult<AdministrativeLocationDto>>();
        Assert.All(enPayload!.Items, g => Assert.Equal(g.NameEn, g.Name));

        // 4. GetById returns 404 when endpoint level does not match record level
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/v1/locations/governorates/EG1309")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/v1/locations/districts/EG01")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/v1/locations/shiyakhas/EG1309")).StatusCode);

        // 5. Tree endpoint: governorate level & invalid level
        var govTree = await _client.GetFromJsonAsync<PagedResult<LocationTreeNodeDto>>(
            "/api/v1/locations/tree?level=governorate&page=1&pageSize=5&lang=en");
        Assert.Equal(5, govTree!.Items.Count);
        Assert.Equal(27, govTree.TotalCount);
        Assert.All(govTree.Items, g => Assert.Empty(g.Children));

        var invalidTreeLevel = await _client.GetAsync("/api/v1/locations/tree?level=invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalidTreeLevel.StatusCode);

        // 6. Hierarchy endpoint for governorate (1 node) and district (2 nodes)
        var govHierarchy = await _client.GetFromJsonAsync<LocationHierarchyResponse>(
            "/api/v1/locations/EG13/hierarchy?lang=en");
        Assert.Single(govHierarchy!.Path);
        Assert.Equal("EG13", govHierarchy.Path[0].Id);
        Assert.Equal("governorate", govHierarchy.Path[0].Level);

        var distHierarchy = await _client.GetFromJsonAsync<LocationHierarchyResponse>(
            "/api/v1/locations/EG1309/hierarchy?lang=en");
        Assert.Equal(2, distHierarchy!.Path.Count);
        Assert.Equal("EG13", distHierarchy.Path[0].Id);
        Assert.Equal("EG1309", distHierarchy.Path[1].Id);
    }
}
