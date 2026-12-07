using System.Text.Json.Nodes;
using Backend.Application.Locations;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Backend.Api.Swagger;

public sealed class LocationsSwaggerSchemaFilter : ISchemaFilter
{
    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (schema is not OpenApiSchema concrete)
        {
            return;
        }

        var example = context.Type switch
        {
            var t when t == typeof(AdministrativeLocationDto) => JsonNode.Parse("""
                {
                  "id": "EG1309",
                  "name": "قسم اول مدينة العاشر من رمضان",
                  "nameEn": "10 Ramadan 1",
                  "nameLocal": "قسم اول مدينة العاشر من رمضان",
                  "slug": "10-ramadan-1-eg1309",
                  "latitude": 30.222,
                  "longitude": 31.732,
                  "level": "district",
                  "parentId": "EG13"
                }
                """),
            var t when t == typeof(AdministrativeLocationDetailDto) => JsonNode.Parse("""
                {
                  "id": "EG1309",
                  "name": "قسم اول مدينة العاشر من رمضان",
                  "nameEn": "10 Ramadan 1",
                  "nameLocal": "قسم اول مدينة العاشر من رمضان",
                  "slug": "10-ramadan-1-eg1309",
                  "latitude": 30.222,
                  "longitude": 31.732,
                  "level": "district",
                  "parentId": "EG13",
                  "parentName": "الشرقية",
                  "parentNameEn": "Sharkia",
                  "parentNameLocal": "الشرقية",
                  "isActive": true,
                  "sourceName": "OCHA COD-AB (HDX)",
                  "sourceVersion": "1.0.0",
                  "childrenCount": 5
                }
                """),
            var t when t == typeof(LocationStatisticsResponse) => JsonNode.Parse("""
                {
                  "country": "eg",
                  "countryNameEn": "Egypt",
                  "countryNameLocal": "مصر",
                  "sourceName": "OCHA COD-AB (HDX)",
                  "sourceUrl": "https://data.humdata.org/dataset/cod-ab-egy",
                  "license": "CC BY-IGO",
                  "version": "1.0.0",
                  "totalLocations": 6108,
                  "governoratesCount": 27,
                  "districtsCount": 365,
                  "shiyakhasCount": 5716,
                  "activeLocationsCount": 6108
                }
                """),
            var t when t == typeof(LocationHierarchyResponse) => JsonNode.Parse("""
                {
                  "locationId": "EG120918",
                  "path": [
                    {
                      "id": "EG12",
                      "name": "الدقهلية",
                      "nameEn": "Dakahlia",
                      "nameLocal": "الدقهلية",
                      "slug": "dakahlia-eg12",
                      "level": "governorate",
                      "parentId": null
                    },
                    {
                      "id": "EG1209",
                      "name": "مركز دكرنس",
                      "nameEn": "Dikirnis",
                      "nameLocal": "مركز دكرنس",
                      "slug": "dikirnis-eg1209",
                      "level": "district",
                      "parentId": "EG12"
                    },
                    {
                      "id": "EG120918",
                      "name": "الجزيره",
                      "nameEn": "Al-Jazira",
                      "nameLocal": "الجزيره",
                      "slug": "-eg120918",
                      "level": "shiyakha",
                      "parentId": "EG1209"
                    }
                  ]
                }
                """),
            var t when t == typeof(LocationTreeNodeDto) => JsonNode.Parse("""
                {
                  "id": "EG02",
                  "name": "الاسكندرية",
                  "nameEn": "Alexandria",
                  "nameLocal": "الاسكندرية",
                  "slug": "alexandria-eg02",
                  "latitude": 30.798,
                  "longitude": 29.708,
                  "level": "governorate",
                  "parentId": null,
                  "children": [
                    {
                      "id": "EG0201",
                      "name": "قسم اول المنتزه",
                      "nameEn": "Montaza 1",
                      "nameLocal": "قسم اول المنتزه",
                      "slug": "montaza-1-eg0201",
                      "latitude": 31.281,
                      "longitude": 30.021,
                      "level": "district",
                      "parentId": "EG02",
                      "children": []
                    }
                  ]
                }
                """),
            _ => null
        };

        if (example is not null)
        {
            concrete.Examples ??= new List<JsonNode>();
            concrete.Examples.Clear();
            concrete.Examples.Add(example);
        }
    }
}
