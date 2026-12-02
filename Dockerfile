FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build
ARG RID=linux-musl-x64
WORKDIR /src

COPY Directory.Packages.props .
COPY src/HouseholdApp.Application/HouseholdApp.Application.csproj src/HouseholdApp.Application/
COPY src/HouseholdApp.ServiceDefaults/HouseholdApp.ServiceDefaults.csproj src/HouseholdApp.ServiceDefaults/
COPY src/HouseholdApp.Web/HouseholdApp.Web.csproj src/HouseholdApp.Web/
COPY src/HouseholdApp.Migrations/HouseholdApp.Migrations.csproj src/HouseholdApp.Migrations/
RUN dotnet restore src/HouseholdApp.Web/HouseholdApp.Web.csproj -r $RID -p:PublishReadyToRun=true

COPY src/HouseholdApp.Application/ src/HouseholdApp.Application/
COPY src/HouseholdApp.ServiceDefaults/ src/HouseholdApp.ServiceDefaults/
COPY src/HouseholdApp.Web/ src/HouseholdApp.Web/
COPY src/HouseholdApp.Migrations/ src/HouseholdApp.Migrations/
RUN dotnet publish src/HouseholdApp.Web/HouseholdApp.Web.csproj -c Release -o /app/publish --no-restore -r $RID --self-contained false -p:PublishReadyToRun=true

# Pyroscope continuous profiler (native CLR profiler). Shipped in the image, switched on
# at runtime via CORECLR_ENABLE_PROFILING + PYROSCOPE_* env vars. Debug info is stripped
# to keep the image small (176 MB -> 15 MB).
FROM alpine:3.22 AS pyroscope
ARG PYROSCOPE_VERSION=1.6.2
ARG PYROSCOPE_SHA256=ea8a638030b6d9086b8949f265db7b9ee132eafbe22f63a90cd89f6cecf73b43
RUN apk add --no-cache binutils curl \
 && curl -fsSL -o /tmp/pyroscope.tar.gz "https://github.com/grafana/pyroscope-dotnet/releases/download/pyroscope-${PYROSCOPE_VERSION}/pyroscope.${PYROSCOPE_VERSION}-musl-x86_64.tar.gz" \
 && echo "${PYROSCOPE_SHA256}  /tmp/pyroscope.tar.gz" | sha256sum -c - \
 && mkdir -p /pyroscope && tar -xzf /tmp/pyroscope.tar.gz -C /pyroscope \
 && strip --strip-debug /pyroscope/*.so

FROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine AS final
RUN apk add --no-cache icu-libs icu-data-full
ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false
COPY --from=pyroscope /pyroscope /pyroscope
# Lets the managed Pyroscope API (span profiles) resolve the native profiler library.
ENV LD_LIBRARY_PATH=/pyroscope
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "HouseholdApp.Web.dll"]
