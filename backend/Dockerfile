FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:8c6edfb26c85153f236d26efebd9ad349aec403583f343f201ee67838b23658d AS build
WORKDIR /src

COPY dotnet-tools.json ./
COPY src/Backend.Domain/Backend.Domain.csproj src/Backend.Domain/
COPY src/Backend.Application/Backend.Application.csproj src/Backend.Application/
COPY src/Backend.Infrastructure/Backend.Infrastructure.csproj src/Backend.Infrastructure/
COPY src/Backend.Api/Backend.Api.csproj src/Backend.Api/

RUN dotnet tool restore && dotnet restore src/Backend.Api/Backend.Api.csproj

COPY src/ src/

RUN dotnet publish src/Backend.Api/Backend.Api.csproj -c Release --no-restore -o /out/app \
    && dotnet tool run dotnet-ef migrations bundle \
        --project src/Backend.Infrastructure/Backend.Infrastructure.csproj \
        --startup-project src/Backend.Api/Backend.Api.csproj \
        --configuration Release \
        --output /out/efbundle \
        --force

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:aac50ceef10391e78a899e3d2ccd00bbafa2dcb56ccf4586cbccf00edb84fc21 AS base
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

FROM base AS migrator
COPY --from=build /out/efbundle /app/efbundle
USER 1654:1654
ENTRYPOINT ["/app/efbundle"]

FROM base AS runtime
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build /out/app /app
USER 1654:1654
HEALTHCHECK --interval=15s --timeout=5s --start-period=15s --retries=3 \
    CMD ["curl", "-fsS", "http://127.0.0.1:8080/health"]
ENTRYPOINT ["dotnet", "Backend.Api.dll"]
