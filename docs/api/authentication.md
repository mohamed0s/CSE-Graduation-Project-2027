# FINDA Authentication API Guide (Frontend & Flutter)

**Base URL (local):** `http://localhost:7000`  
**Swagger UI (Development):** `http://localhost:7000/swagger`  
**OpenAPI JSON (Development):** `http://localhost:7000/swagger/v1/swagger.json`

---

## 1. Authentication & Token Lifecycle Overview

1. **Register (`POST /api/v1/auth/register`)**: Creates a `PENDING_VERIFICATION` account (`CUSTOMER` role), normalizes email and phone (E.164), and dispatches a **6-digit SMS OTP** (expires in **5 minutes**, **60s** resend cooldown, **5/hour** cap). **No tokens are issued here.**
2. **Verify Phone (`POST /api/v1/auth/verify-phone`)**: Verifies the 6-digit OTP (max **5 attempts**), sets `phoneVerifiedAt`, activates the account (`ACTIVE`), and returns `accessToken` (**15 minutes**) + `refreshToken` (**14 days**).
3. **Login (`POST /api/v1/auth/login`)**: Accepts a single `identifier` (either **email** or **phone number**) + `password`. Only `ACTIVE` accounts with `phoneVerifiedAt != null` can log in.
4. **Refresh (`POST /api/v1/auth/refresh`)**: Rotates the refresh token. Presenting an already-revoked refresh token triggers **reuse detection** and revokes **all** active sessions for that user.
5. **Logout (`POST /api/v1/auth/logout`)**: Works using possession of the valid `refreshToken` alone (even if `Authorization` is omitted or the access JWT has expired). Revokes **only the supplied refresh token** (other sessions stay active). Repeated logout calls with an already-revoked token are idempotent (`204 No Content`) and do **not** trigger reuse detection. Stateless access JWTs remain valid until `expiresAt`; Flutter must immediately delete both tokens from `flutter_secure_storage`.
6. **Forgot / Reset Password (`POST /api/v1/auth/forgot-password`, `POST /api/v1/auth/reset-password`)**: **Email-only** recovery for `ACTIVE`, phone-verified accounts. Reset tokens expire in **30 minutes**, are single-use, and revoke **all** active refresh tokens on success.

---

## 2. Phone & Email Normalization Rules

- **Phone Number (`phoneNumber` / `identifier`):**
  - Egyptian local mobile numbers (`010...`, `011...`, `012...`, `015...`, 11 digits) and `201...` (12 digits) are normalized to E.164 (`+201010122847`).
  - Valid international E.164 numbers (`^\+[1-9][0-9]{7,14}$`) are accepted.
- **Email (`email` / `identifier`):** Trimmed and lowercased (`Trim().ToLowerInvariant()`). Email verification is **not** required.

---

## 3. Endpoint Reference

| Method | Route | Auth | Success Status | Rate Limit |
| :--- | :--- | :--- | :--- | :--- |
| `POST` | `/api/v1/auth/register` | Public | `202 Accepted` | `RegisterPolicy` (10/5m per IP) + 60s phone cooldown + 5/hr |
| `POST` | `/api/v1/auth/verify-phone` | Public | `200 OK` | `VerifyPhonePolicy` (15/5m per IP) + 5 attempts/OTP (`400 OTP_MAX_ATTEMPTS`) |
| `POST` | `/api/v1/auth/resend-otp` | Public | `200 OK` | `ResendOtpPolicy` (10/5m per IP) + 60s phone cooldown + 5/hr |
| `POST` | `/api/v1/auth/login` | Public | `200 OK` | `LoginPolicy` (15/5m per IP) + 60s lockout after 5 failed attempts |
| `POST` | `/api/v1/auth/forgot-password` | Public | `200 OK` | `ForgotPasswordPolicy` (10/5m per IP) + 60s email cooldown + 5/hr |
| `POST` | `/api/v1/auth/reset-password` | Public | `204 No Content` | `ResetPasswordPolicy` (10/5m per IP) |
| `POST` | `/api/v1/auth/refresh` | Public | `200 OK` | `RefreshPolicy` (30/5m per IP) |
| `POST` | `/api/v1/auth/logout` | Public (refresh token) | `204 No Content` | Idempotent |
| `GET` | `/api/v1/auth/me` | `Bearer JWT` | `200 OK` | — |

---

### `POST /api/v1/auth/register`
- **Headers:** `Content-Type: application/json`
- **Request:**
```json
{
  "email": "salma@example.com",
  "password": "StrongPassword123",
  "fullName": "Salma Ali",
  "phoneNumber": "01010122847"
}
```
- **Response `202 Accepted`:**
```json
{
  "userId": "019368b0-1234-7abc-8def-0123456789ab",
  "phoneNumber": "+201010122847",
  "status": "PENDING_VERIFICATION",
  "otpExpiresAt": "2026-12-07T10:05:00Z",
  "resendAvailableAt": "2026-12-07T10:01:00Z"
}
```
- **Errors:** `400` (validation), `409` (email/phone conflict), `429` (cooldown/hourly cap/IP limit), `502` (SMS gateway failure; cooldown cleared for immediate retry).

---

### `POST /api/v1/auth/verify-phone`
- **Request:**
```json
{
  "phoneNumber": "01010122847",
  "otp": "482910"
}
```
- **Response `200 OK` (`AuthResponse`):**
```json
{
  "accessToken": "eyJhbGciOiJIUzI1NiIs...",
  "expiresAt": "2026-12-07T10:15:00Z",
  "refreshToken": "opaque_64_byte_refresh_token",
  "user": {
    "id": "019368b0-1234-7abc-8def-0123456789ab",
    "email": "salma@example.com",
    "fullName": "Salma Ali",
    "roles": ["CUSTOMER"]
  }
}
```
- **Errors:** `400` (`OTP_EXPIRED`, `OTP_MAX_ATTEMPTS`, or validation), `401` (invalid code or no active OTP — enumeration-safe), `403` (`ACCOUNT_INACTIVE`), `429`.

---

### `POST /api/v1/auth/resend-otp`
- **Request:** `{ "phoneNumber": "+201010122847" }`
- **Response `200 OK` (uniform regardless of account state):**
```json
{
  "message": "If an unverified account exists for this phone number, a verification code has been sent.",
  "resendAvailableAt": "2026-12-07T10:02:00Z"
}
```
- **Errors:** `400`, `429` (`Retry-After` header + `retryAfterSeconds`), `502`.

---

### `POST /api/v1/auth/login`
- **Request (Email OR Phone):**
```json
{
  "identifier": "01010122847",
  "password": "StrongPassword123"
}
```
- **Response `200 OK`:** `AuthResponse` (same schema as `/verify-phone`).
- **Throttling:**
  - **Per-account failure lockout:** 5 failed password attempts within 60 seconds lock the account across both its normalized email and normalized phone number (`User.Id` + identifier keys), returning `429` (`RATE_LIMIT_EXCEEDED`) with `Retry-After`, `RateLimit-Remaining: 0`, and `RateLimit-Reset`. Unrelated accounts sharing the same NAT IP are not blocked.
  - **Shared-NAT IP guard:** `LoginPolicy` allows `100` requests / 5 minutes per client IP (`RateLimiting:LoginIpPermitLimit`).
- **Errors:** `400`, `401` (invalid credentials), `403` (`errorCode: "PHONE_NOT_VERIFIED"` if pending; `"ACCOUNT_INACTIVE"` if suspended/deleted), `429`.

---

### `POST /api/v1/auth/forgot-password` & `POST /api/v1/auth/reset-password`
- **Forgot Password Request:** `{ "email": "salma@example.com" }` → **`200 OK`**:
  `{ "message": "If an active account exists for this email, password reset instructions have been sent." }`
- **Reset Password Request:** `{ "token": "<token-from-email>", "newPassword": "NewStrongPassword456" }` → **`204 No Content`**
- **Errors:** `400` (`INVALID_RESET_TOKEN` or weak password), `403` (`ACCOUNT_INACTIVE`), `429`.

---

### `POST /api/v1/auth/refresh`, `POST /api/v1/auth/logout`, `GET /api/v1/auth/me`
- **Refresh:** `{ "refreshToken": "..." }` → `200 OK` (`AuthResponse`) | `401` (invalid/expired/reused) | `403` (`ACCOUNT_INACTIVE`).
- **Logout (`Bearer JWT`):** `{ "refreshToken": "..." }` → `204 No Content` | `401`.
- **Me (`Bearer JWT`):** → `200 OK` (`CurrentUserProfileDto` including `phoneVerifiedAt`, `roles`, `selectedZoneId`, `defaultAddress`) | `401` | `403` (`ACCOUNT_INACTIVE`) | `404`.

---

## 4. Error Format, CORS & Reverse Proxy Notes
- **Error Format (`application/problem+json`):** All errors—including malformed JSON, model-binding failures (`InvalidModelStateResponseFactory`), and FluentValidation errors—use RFC 7807 `ProblemDetails` (`type`, `title`, `status`, `detail`, `instance`, `traceId`), with camelCase `errors` on `400`, `errorCode` on domain errors (`PHONE_NOT_VERIFIED`, `OTP_EXPIRED`, `OTP_MAX_ATTEMPTS`, `INVALID_RESET_TOKEN`, `ACCOUNT_INACTIVE`, `RATE_LIMIT_EXCEEDED`, `SMS_DELIVERY_FAILED`), and `Retry-After`, `RateLimit-Remaining: 0`, `RateLimit-Reset`, plus `retryAfterSeconds` on `429`.
- **CORS:** Explicit origin allowlisting via `Cors:AllowedOrigins` (default `http://localhost:3000`; `appsettings.Development.json` also includes `5173`, `8080`, `7000`, `127.0.0.1:3000`; Production must set `Cors__AllowedOrigins__0` etc. — no `AllowAnyOrigin`), explicit methods (`GET, POST, PUT, PATCH, DELETE, OPTIONS`) and headers (`Authorization, Content-Type, X-Correlation-Id, X-Dev-Otp-Key`), and `Cors:AllowCredentials` defaulting to `false`. Native Flutter mobile clients do not send browser CORS `Origin` headers.
- **Reverse Proxy:** `ForwardedHeadersOptions` trusts only explicitly configured `ReverseProxy:KnownProxies` / `ReverseProxy:KnownNetworks`.
- **SMS Acceptance vs. Handset Delivery:** `POST /api/v1/auth/register` and `POST /api/v1/auth/resend-otp` return `202` / `200` only after synchronous SMS provider dispatch succeeds; synchronous rejection or timeout returns `502 SMS_DELIVERY_FAILED` without deleting the pending user. Downstream carrier/handset delivery depends on the configured vendor and asynchronous delivery webhooks (not yet wired).

---

## 5. Development-Only Retrieval Endpoints (Local Testing Only)
- `GET /api/v1/auth/dev/latest-otp?phoneNumber=...`
- `GET /api/v1/auth/dev/latest-reset-email?email=...`
- **Disabled by default.** Available **only** when `ASPNETCORE_ENVIRONMENT=Development` AND `Otp:EnableDevRetrievalEndpoint=true` (User Secrets).
- Restricted to **loopback IPs and loopback `Host` / `X-Forwarded-Host` headers** (`localhost`, `127.0.0.1`, `::1`) so public tunnels return `404`, and requires header `X-Dev-Otp-Key` matching `Otp:DevRetrievalKey` (min 32 chars). **Swagger UI and dev endpoints are disabled in Staging and Production.**
