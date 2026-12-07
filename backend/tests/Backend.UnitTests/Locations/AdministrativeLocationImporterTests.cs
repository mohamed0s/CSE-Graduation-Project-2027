using System.Text.Json;
using Backend.Domain.Exceptions;
using Backend.Infrastructure.Data;
using static Backend.Infrastructure.Data.AdministrativeLocationImporter;

namespace Backend.UnitTests.Locations;

public class AdministrativeLocationImporterTests
{
    private static string GetDatasetPath() =>
        Path.Combine(AppContext.BaseDirectory, "Data", "egypt-administrative-divisions.json");

    [Fact]
    public async Task RealDataset_ShouldDeserializeAndPassAllValidationChecks()
    {
        var path = GetDatasetPath();
        Assert.True(File.Exists(path), $"Expected dataset file at '{path}'.");

        await using var stream = File.OpenRead(path);
        var dataset = await JsonSerializer.DeserializeAsync<AdministrativeLocationDataset>(
            stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        Assert.NotNull(dataset);
        ValidateDataset(dataset!);

        Assert.Equal(27, dataset!.Data!.Governorate!.Count);
        Assert.Equal(365, dataset.Data.District!.Count);
        Assert.Equal(5716, dataset.Data.Shiyakha!.Count);
    }

    [Fact]
    public void ValidateDataset_ShouldRejectIncorrectCounts()
    {
        var dataset = CreateValidMinimalStructureWithExactCounts();
        dataset.Data!.Governorate!.RemoveAt(0);

        var ex = Assert.Throws<DomainValidationException>(() => ValidateDataset(dataset));
        Assert.Contains("Expected 27 governorates", ex.Message);
    }

    [Fact]
    public void ValidateDataset_ShouldRejectDuplicateIds()
    {
        var dataset = CreateValidMinimalStructureWithExactCounts();
        dataset.Data!.Governorate![1].Id = dataset.Data.Governorate[0].Id;

        var ex = Assert.Throws<DomainValidationException>(() => ValidateDataset(dataset));
        Assert.Contains("Duplicate location id", ex.Message);
    }

    [Fact]
    public void ValidateDataset_ShouldRejectInvalidDistrictParentReference()
    {
        var dataset = CreateValidMinimalStructureWithExactCounts();
        dataset.Data!.District![0].ParentId = "EG9999";

        var ex = Assert.Throws<DomainValidationException>(() => ValidateDataset(dataset));
        Assert.Contains("unknown governorate parent_id", ex.Message);
    }

    [Fact]
    public void ValidateDataset_ShouldRejectInvalidShiyakhaParentReference()
    {
        var dataset = CreateValidMinimalStructureWithExactCounts();
        dataset.Data!.Shiyakha![0].ParentId = "EG999999";

        var ex = Assert.Throws<DomainValidationException>(() => ValidateDataset(dataset));
        Assert.Contains("unknown district parent_id", ex.Message);
    }

    [Fact]
    public void ValidateDataset_ShouldRejectOutOfRangeCoordinates()
    {
        var dataset = CreateValidMinimalStructureWithExactCounts();
        dataset.Data!.Governorate![0].Lat = 95.0;

        var ex = Assert.Throws<DomainValidationException>(() => ValidateDataset(dataset));
        Assert.Contains("invalid latitude", ex.Message);
    }

    [Fact]
    public void ValidateDataset_ShouldRejectMissingRequiredNames()
    {
        var dataset = CreateValidMinimalStructureWithExactCounts();
        dataset.Data!.Governorate![0].NameEn = "   ";

        var ex = Assert.Throws<DomainValidationException>(() => ValidateDataset(dataset));
        Assert.Contains("name_en", ex.Message);
    }

    private static AdministrativeLocationDataset CreateValidMinimalStructureWithExactCounts()
    {
        var govs = Enumerable.Range(1, ExpectedGovernorateCount)
            .Select(i => new DatasetRecord
            {
                Id = $"EG{i:D2}",
                NameEn = $"Gov {i}",
                NameLocal = $"محافظة {i}",
                Slug = $"gov-{i}",
                Lat = 30.0,
                Lon = 31.0
            })
            .ToList();

        var dists = Enumerable.Range(1, ExpectedDistrictCount)
            .Select(i => new DatasetRecord
            {
                Id = $"EG01{i:D3}",
                NameEn = $"District {i}",
                NameLocal = $"مركز {i}",
                Slug = $"dist-{i}",
                Lat = 30.1,
                Lon = 31.1,
                ParentId = "EG01"
            })
            .ToList();

        var shiyakhas = Enumerable.Range(1, ExpectedShiyakhaCount)
            .Select(i => new DatasetRecord
            {
                Id = $"EG01001{i:D4}",
                NameEn = $"Shiyakha {i}",
                NameLocal = $"شياخة {i}",
                Slug = $"shiy-{i}",
                Lat = 30.2,
                Lon = 31.2,
                ParentId = "EG01001"
            })
            .ToList();

        return new AdministrativeLocationDataset
        {
            Meta = new DatasetMeta
            {
                Country = "eg",
                Version = "1.0.0",
                Source = new DatasetSource
                {
                    Name = "OCHA COD-AB (HDX)",
                    Url = "https://data.humdata.org/dataset/cod-ab-egy",
                    License = "CC BY-IGO"
                },
                Stats = new DatasetStats
                {
                    Governorate = ExpectedGovernorateCount,
                    District = ExpectedDistrictCount,
                    Shiyakha = ExpectedShiyakhaCount
                }
            },
            Data = new DatasetData
            {
                Governorate = govs,
                District = dists,
                Shiyakha = shiyakhas
            }
        };
    }
}
