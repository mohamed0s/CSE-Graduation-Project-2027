# FINDA Egyptian Administrative Locations API

Read-only reference API for Egypt's official administrative hierarchy (`/api/v1/locations`).

> [!IMPORTANT]
> **Domain Separation:** Administrative locations represent Egypt's official geographic/governmental hierarchy. They are **separate** from FINDA service `zones` (`zones` table), which model FINDA service coverage polygons using PostGIS geometries.

---

## 1. Data Source & Attribution

- **Dataset:** Egypt Administrative Divisions (`egypt-administrative-divisions.json`)
- **Source:** OCHA COD-AB (HDX) — <https://data.humdata.org/dataset/cod-ab-egy>
- **License:** `CC BY-IGO`
- **Country:** Egypt (`eg` / مصر)
- **Version:** `1.0.0` (Generated: `2026-05-29`)
- **Record Counts:**
  - **27** Governorates (`governorate` / محافظة)
  - **365** Districts (`district` / مركز أو قسم)
  - **5,716** Shiyakhas (`shiyakha` / شياخة)
  - **6,108** total records

---

## 2. Administrative Hierarchy & Terminology

| Level Key | Arabic Term | English Term | Parent Level | Notes |
| :--- | :--- | :--- | :--- | :--- |
| `governorate` | محافظة | Governorate | `null` | Top-level administrative division (`EG01`–`EG35`). |
| `district` | مركز / قسم | District | `governorate` | Second-level division (marakaz, qism, new cities). |
| `shiyakha` | شياخة | Shiyakha | `district` | Third-level administrative subdivision (urban quarters, villages, or sheyakhas; do not assume all shiyakhas are rural villages). |

Source IDs (e.g., `EG01`, `EG1309`, `EG120918`) are preserved as strings and must never be converted to integers or replaced with display names.

---

## 3. Database Model (`administrative_locations`)

- **Table:** `administrative_locations`
- **Primary Key:** `id` (`varchar(32)`, source identifier, `pk_administrative_locations`)
- **Columns:**
  - `name_en` (`varchar(200)`) — English name
  - `name_local` (`varchar(200)`) — Arabic name
  - `slug` (`varchar(200)`, unique `uq_administrative_locations_slug`)
  - `latitude` (`double precision`, check `-90..90`)
  - `longitude` (`double precision`, check `-180..180`)
  - `level` (`varchar(30)`, check `IN ('GOVERNORATE','DISTRICT','SHIYAKHA')`)
  - `parent_id` (`varchar(32)`, nullable FK with `ON DELETE RESTRICT` to `administrative_locations.id`)
  - `is_active` (`boolean`, default `true`)
  - `source_name` (`varchar(100)`, default `'OCHA COD-AB (HDX)'`)
  - `source_version` (`varchar(32)`, default `'1.0.0'`)
  - `is_manually_managed` (`boolean`, default `false`) — protects manually curated rows from automated re-import overwrites
  - `created_at`, `updated_at` (`timestamptz`)
- **Indexes:** `uq_administrative_locations_slug`, `ix_administrative_locations_parent_id`, `ix_administrative_locations_level_is_active`, `ix_administrative_locations_parent_id_level_is_active`, `ix_administrative_locations_name_en`, `ix_administrative_locations_name_local`.

---

## 4. Migration & Import Procedure (Development)

The API never runs migrations or imports automatically on startup.

1. **Apply the EF Core migration:**
   ```bash
   cd backend
   dotnet ef database update --project src/Backend.Infrastructure --startup-project src/Backend.Api
   ```

2. **Run the idempotent dataset importer (Development only):**
   ```bash
   cd backend
   dotnet run --project src/Backend.Api -- --seed-locations
   ```

The importer validates metadata, exact counts (`27 / 365 / 5,716`), unique IDs/slugs, coordinate bounds, and parent-child references before upserting in parent-first order inside a database transaction. Re-running it is safe and idempotent, and records with `is_manually_managed = true` are never overwritten.

---

## 5. Endpoints (`/api/v1/locations`)

All endpoints are public (`AllowAnonymous`), read-only (`GET`), and return `application/json` (or `application/problem+json` on errors). Responses include `Cache-Control: public, max-age=3600`.

### Common Query Parameters

| Parameter | Default | Constraints | Description |
| :--- | :--- | :--- | :--- |
| `lang` | `ar` | `ar` or `en` | Controls the resolved `name` field. Both `nameEn` and `nameLocal` are **always** returned. |
| `page` | `1` | `>= 1` | 1-based page number (collection endpoints). |
| `pageSize` | `20` | `1..100` | Page size (collection endpoints). |

### Endpoint Reference

1. `GET /api/v1/locations/governorates` — Paginated list of governorates.
2. `GET /api/v1/locations/governorates/{id}` — Governorate details (`404` if not found).
3. `GET /api/v1/locations/governorates/{id}/districts` — Paginated districts in a governorate (`404` if governorate not found).
4. `GET /api/v1/locations/districts/{id}` — District details (`404` if not found).
5. `GET /api/v1/locations/districts/{id}/shiyakhas` — Paginated shiyakhas in a district (`404` if district not found).
6. `GET /api/v1/locations/shiyakhas/{id}` — Shiyakha details (`404` if not found).
7. `GET /api/v1/locations/{id}/children` — Paginated immediate children of any location (`404` if not found).
8. `GET /api/v1/locations/{id}/hierarchy` — Full ancestry path from governorate to `{id}` (`404` if not found).
9. `GET /api/v1/locations/search?q={query}&level={level}&parentId={parentId}` — Case-insensitive English and Arabic substring search. `q` is required (`400` if empty).
10. `GET /api/v1/locations/tree?level={level}&governorateId={id}` — Paginated hierarchical tree. Defaults to `level=district`. Requesting `level=shiyakha` requires `governorateId`.
11. `GET /api/v1/locations/statistics` — Counts by level and OCHA COD-AB attribution metadata.

---

## 6. Response Examples

### Arabic (`?lang=ar`, default)

`GET /api/v1/locations/districts/EG1309`

```json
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
```

### English (`?lang=en`)

`GET /api/v1/locations/governorates?lang=en&page=1&pageSize=2`

```json
{
  "items": [
    {
      "id": "EG02",
      "name": "Alexandria",
      "nameEn": "Alexandria",
      "nameLocal": "الاسكندرية",
      "slug": "alexandria-eg02",
      "latitude": 30.798,
      "longitude": 29.708,
      "level": "governorate",
      "parentId": null
    },
    {
      "id": "EG28",
      "name": "Aswan",
      "nameEn": "Aswan",
      "nameLocal": "أسوان",
      "slug": "aswan-eg28",
      "latitude": 23.697,
      "longitude": 32.725,
      "level": "governorate",
      "parentId": null
    }
  ],
  "page": 1,
  "pageSize": 2,
  "totalCount": 27,
  "totalPages": 14
}
```

### Error Examples (`application/problem+json`)

**404 Not Found:**
```json
{
  "type": "https://finda.app/errors/404",
  "title": "Not Found",
  "status": 404,
  "detail": "Governorate 'EG9999' was not found.",
  "instance": "/api/v1/locations/governorates/EG9999",
  "traceId": "00-..."
}
```

**400 Bad Request:**
```json
{
  "type": "https://finda.app/errors/400",
  "title": "Bad Request",
  "status": 400,
  "detail": "Search query 'q' must not be empty.",
  "instance": "/api/v1/locations/search",
  "traceId": "00-...",
  "errorCode": "INVALID_SEARCH_QUERY"
}
```

---

## 7. Client Consumption Guide (Web & Mobile)

- **Cascading Selectors (Governorate -> District -> Shiyakha):**
  1. Load `GET /api/v1/locations/governorates?pageSize=30&lang={ar|en}`.
  2. On governorate selection (`govId`), call `GET /api/v1/locations/governorates/{govId}/districts?pageSize=100&lang={ar|en}`.
  3. On district selection (`distId`), call `GET /api/v1/locations/districts/{distId}/shiyakhas?pageSize=100&lang={ar|en}`.
- **Always Persist `id`:** Store the string `id` (e.g., `"EG1309"`) in client forms/requests, never the display name.
- **Instant Language Switching:** Because every response includes both `nameEn` and `nameLocal`, clients can switch UI language without re-fetching.
- **Autocomplete:** Use `GET /api/v1/locations/search?q={term}&pageSize=20` with debounced input (e.g., 250–300ms).
