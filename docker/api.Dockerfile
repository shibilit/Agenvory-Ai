# The API, and the migrator — the same image run with --migrate.
#
# One image for both because they are the same application: the migrator needs the
# exact EF model the API will query against, and a separate image built at a separate
# time is how a deployment ends up migrating to one schema and serving another.
#
# Build from the repository root:
#   docker build -f docker/api.Dockerfile -t agenvory-api .

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# Project files first, restored on their own. This layer is cached until a dependency
# actually changes, so an ordinary source edit does not re-download the world.
COPY Agenvory.sln ./
COPY src/Agenvory.Domain/Agenvory.Domain.csproj src/Agenvory.Domain/
COPY src/Agenvory.Application/Agenvory.Application.csproj src/Agenvory.Application/
COPY src/Agenvory.Infrastructure/Agenvory.Infrastructure.csproj src/Agenvory.Infrastructure/
COPY src/Agenvory.API/Agenvory.API.csproj src/Agenvory.API/
COPY src/Agenvory.Worker/Agenvory.Worker.csproj src/Agenvory.Worker/
COPY src/Agenvory.UnitTests/Agenvory.UnitTests.csproj src/Agenvory.UnitTests/
COPY src/Agenvory.IntegrationTests/Agenvory.IntegrationTests.csproj src/Agenvory.IntegrationTests/

RUN dotnet restore src/Agenvory.API/Agenvory.API.csproj

COPY src/ src/

RUN dotnet publish src/Agenvory.API/Agenvory.API.csproj \
    -c Release \
    -o /app \
    --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# The .NET runtime images carry no HTTP client at all -- no curl, no wget -- so a
# container healthcheck has nothing to call the readiness endpoint with. Found the
# direct way: the API was serving 200s while Docker reported it unhealthy and refused
# to start anything downstream. curl is a few hundred kilobytes and the smallest
# honest fix; the alternative is no healthcheck, which leaves compose and every
# orchestrator unable to tell a started container from a ready one.
USER root
RUN apt-get update     && apt-get install -y --no-install-recommends curl     && rm -rf /var/lib/apt/lists/*

# The workspace the file tools are confined to.
ENV Workspace__RootPath=/app/workspace

COPY --from=build --chown=app:app /app .

# Created while still root, then handed over. WORKDIR makes /app root-owned, so a
# non-root process cannot create a directory inside it -- and the application does
# exactly that at startup. Doing it here, with the ownership set, is what lets the
# USER switch below actually work.
RUN mkdir -p /app/workspace && chown app:app /app/workspace

# Non-root from here on. The .NET images ship an `app` user for this; running as root
# would turn any remote-code bug into a root compromise of the container, and nothing
# here needs the privilege.
USER app

EXPOSE 8080
ENV ASPNETCORE_HTTP_PORTS=8080

ENTRYPOINT ["dotnet", "Agenvory.API.dll"]
