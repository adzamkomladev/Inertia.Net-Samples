# syntax=docker/dockerfile:1
# Production image: web app, embedded V8 SSR, jobs and crons. Port 8080, health /health,
# volume /data. Uses external PostgreSQL (for example a Coolify database) via DATABASE_URL (see docs/DEPLOY.md).
# The runtime is Ubuntu 24.04 (glibc 2.39) because Inertia.Net.Ssr.V8 does not run on Alpine/musl.

# 1. Frontend: client bundle (wwwroot/build) + embedded SSR bundle (ssr/embedded.js). Bun is build-only.
FROM oven/bun:1-alpine AS web
WORKDIR /src
COPY src/TechLandier/package.json src/TechLandier/bun.lock ./
RUN bun install --frozen-lockfile
COPY src/TechLandier/vite.config.ts src/TechLandier/tsconfig.json src/TechLandier/components.json ./
COPY src/TechLandier/ClientApp ./ClientApp
COPY src/TechLandier/wwwroot/pwa/offline.html ./wwwroot/pwa/offline.html
COPY src/TechLandier/wwwroot/icons ./wwwroot/icons
RUN bun run build

# 2. Backend: SDK only in this stage.
FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble AS api
WORKDIR /src
COPY src/TechLandier/TechLandier.csproj ./
RUN dotnet restore -r linux-x64
COPY src/TechLandier/ ./
# The embedded bundle is a frontend build artifact; copy it in before the publish that includes it.
COPY --from=web /src/ssr/embedded.js ./ssr/embedded.js
# RID-specific framework-dependent publish keeps only the native assets the glibc runtime needs.
RUN dotnet publish -c Release -r linux-x64 --self-contained false -o /app --no-restore /p:UseAppHost=false

# 3. Runtime: Ubuntu ASP.NET with the embedded V8 native library. ICU and tzdata stay because the storefront
# formats money and business hours in named time zones. QuestPDF (receipt and statement PDFs) ships its glibc
# natives (libquestpdf_skia.so, libquestpdf_qpdf.so) in the linux-x64 publish. No fontconfig or font packages:
# the app turns system fonts off and renders with the Lato font embedded in QuestPDF.
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-noble
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /data \
    && chown -R $APP_UID:$APP_UID /data
WORKDIR /app
COPY --from=api /app ./
COPY --from=web /src/wwwroot/build ./wwwroot/build
COPY --from=web /src/wwwroot/sw.js ./wwwroot/sw.js
COPY --from=web /src/wwwroot/pwa/library.js ./wwwroot/pwa/library.js
COPY --from=web /src/ssr ./ssr

# /data holds the Data Protection keys and captured mail.
VOLUME /data
ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=8080 \
    DATA_DIR=/data \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false \
    DOTNET_gcServer=0
EXPOSE 8080
USER $APP_UID

# curl is installed above for this probe. start-period covers migrations on first boot.
HEALTHCHECK --interval=15s --timeout=5s --start-period=60s --retries=3 \
  CMD ["curl", "--fail", "--silent", "--show-error", "--max-time", "3", "http://127.0.0.1:8080/health"]

ENTRYPOINT ["dotnet", "TechLandier.dll"]
