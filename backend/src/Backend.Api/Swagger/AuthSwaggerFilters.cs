using System.Text.Json.Nodes;
using Backend.Application.Auth;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Backend.Api.Swagger;

public sealed class AuthSwaggerSchemaFilter : ISchemaFilter
{
    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (schema is not OpenApiSchema concrete)
        {
            return;
        }

        var example = context.Type switch
        {
            var t when t == typeof(RegisterRequest) => JsonNode.Parse("""
                {
                  "email": "salma@example.com",
                  "password": "StrongPassword123",
                  "fullName": "Salma Ali",
                  "phoneNumber": "01010122847"
                }
                """),
            var t when t == typeof(RegisterResponse) => JsonNode.Parse("""
                {
                  "userId": "019368b0-1234-7abc-8def-0123456789ab",
                  "phoneNumber": "+201010122847",
                  "status": "PENDING_VERIFICATION",
                  "otpExpiresAt": "2026-12-07T10:05:00Z",
                  "resendAvailableAt": "2026-12-07T10:01:00Z"
                }
                """),
            var t when t == typeof(VerifyPhoneRequest) => JsonNode.Parse("""
                {
                  "phoneNumber": "01010122847",
                  "otp": "482910"
                }
                """),
            var t when t == typeof(ResendOtpRequest) => JsonNode.Parse("""
                {
                  "phoneNumber": "+201010122847"
                }
                """),
            var t when t == typeof(ResendOtpResponse) => JsonNode.Parse("""
                {
                  "message": "If an unverified account exists for this phone number, a verification code has been sent.",
                  "resendAvailableAt": "2026-12-07T10:02:00Z"
                }
                """),
            var t when t == typeof(LoginRequest) => JsonNode.Parse("""
                {
                  "identifier": "01010122847",
                  "password": "StrongPassword123"
                }
                """),
            var t when t == typeof(ForgotPasswordRequest) => JsonNode.Parse("""
                {
                  "email": "salma@example.com"
                }
                """),
            var t when t == typeof(ForgotPasswordResponse) => JsonNode.Parse("""
                {
                  "message": "If an active account exists for this email, password reset instructions have been sent."
                }
                """),
            var t when t == typeof(ResetPasswordRequest) => JsonNode.Parse("""
                {
                  "token": "opaque_reset_token_from_email",
                  "newPassword": "NewStrongPassword456"
                }
                """),
            var t when t == typeof(RefreshTokenRequest) => JsonNode.Parse("""
                {
                  "refreshToken": "opaque_64_byte_refresh_token"
                }
                """),
            var t when t == typeof(LogoutRequest) => JsonNode.Parse("""
                {
                  "refreshToken": "opaque_64_byte_refresh_token"
                }
                """),
            var t when t == typeof(AuthResponse) => JsonNode.Parse("""
                {
                  "accessToken": "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...",
                  "expiresAt": "2026-12-07T10:15:00Z",
                  "refreshToken": "opaque_64_byte_refresh_token",
                  "user": {
                    "id": "019368b0-1234-7abc-8def-0123456789ab",
                    "email": "salma@example.com",
                    "fullName": "Salma Ali",
                    "roles": ["CUSTOMER"]
                  }
                }
                """),
            var t when t == typeof(CurrentUserProfileDto) => JsonNode.Parse("""
                {
                  "id": "019368b0-1234-7abc-8def-0123456789ab",
                  "email": "salma@example.com",
                  "fullName": "Salma Ali",
                  "phoneNumber": "+201010122847",
                  "status": "ACTIVE",
                  "roles": ["CUSTOMER"],
                  "selectedZoneId": null,
                  "defaultAddress": null,
                  "phoneVerifiedAt": "2026-12-07T10:01:30Z"
                }
                """),
            _ => null
        };

        if (example is not null)
        {
            concrete.Examples = [example];
        }
    }
}

public sealed class AuthSwaggerOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var relativePath = context.ApiDescription.RelativePath ?? string.Empty;
        if (!relativePath.StartsWith("api/v1/auth/dev/", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = "X-Dev-Otp-Key",
            In = ParameterLocation.Header,
            Required = true,
            Description = "Development retrieval secret matching Otp:DevRetrievalKey (min 32 chars). Loopback requests only.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String }
        });
    }
}
