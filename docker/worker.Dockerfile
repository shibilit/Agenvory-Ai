# The Worker: claims queued runs and executes them.
#
# Build from the repository root:
#   docker build -f docker/worker.Dockerfile -t agenvory-worker .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Agenvory.sln ./
COPY src/Agenvory.Domain/Agenvory.Domain.csproj src/Agenvory.Domain/
COPY src/Agenvory.Application/Agenvory.Application.csproj src/Agenvory.Application/
COPY src/Agenvory.Infrastructure/Agenvory.Infrastructure.csproj src/Agenvory.Infrastructure/
COPY src/Agenvory.API/Agenvory.API.csproj src/Agenvory.API/
COPY src/Agenvory.Worker/Agenvory.Worker.csproj src/Agenvory.Worker/
COPY src/Agenvory.UnitTests/Agenvory.UnitTests.csproj src/Agenvory.UnitTests/
COPY src/Agenvory.IntegrationTests/Agenvory.IntegrationTests.csproj src/Agenvory.IntegrationTests/

RUN dotnet restore src/Agenvory.Worker/Agenvory.Worker.csproj

COPY src/ src/

RUN dotnet publish src/Agenvory.Worker/Agenvory.Worker.csproj \
    -c Release \
    -o /app \
    --no-restore

# The runtime image, not aspnet: the Worker serves no HTTP and the smaller base is one
# fewer surface to patch.
FROM mcr.microsoft.com/dotnet/runtime:11.0 AS runtime
WORKDIR /app

# The workspace the file tools are confined to.
ENV Workspace__RootPath=/app/workspace

COPY --from=build --chown=app:app /app .

# Created while still root, then handed over. WORKDIR makes /app root-owned, so a
# non-root process cannot create a directory inside it -- and the application does
# exactly that at startup.
RUN mkdir -p /app/workspace && chown app:app /app/workspace

# Non-root from here on.
USER app

# No healthcheck, and no port. A worker is healthy when it is claiming runs, which
# nothing outside it can observe without an endpoint this process has no other reason
# to serve. A crash exits the process and the restart policy handles it; a wedged one
# is caught by the lease reaper returning its run to the queue, which is the mechanism
# that already exists for exactly this.
ENTRYPOINT ["dotnet", "Agenvory.Worker.dll"]
