# Production image: one container with the ASP.NET Core server serving the built web UI. The SQLite database, the keys and (by default)
# the backups live in /data.
#   docker build -t app:local .                       (the build arguments below are optional; start.ps1 and the CI workflow pass them)
#   docker run -p 8080:8080 -v appdata:/data app:local

FROM node:26-alpine AS frontend
WORKDIR /src
# The product name and the logo come from the brand files next to frontend/
COPY branding.json ./
COPY branding ./branding
COPY frontend/package.json frontend/package-lock.json ./frontend/
RUN cd frontend && npm ci --no-fund --no-audit --ignore-scripts
# The frontend unit tests import these script files and are typechecked by the build (tsc -b); they stay in this stage only
COPY scripts/handbook-anchors.ts scripts/license-policy.ts scripts/license-policy.json ./scripts/
COPY frontend ./frontend
RUN cd frontend && npm run build

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS backend
WORKDIR /src
# Directory.Build.props reads the product name from branding.json
COPY global.json Directory.Build.props Directory.Packages.props branding.json ./
COPY src/Cv.Server/Cv.Server.csproj ./src/Cv.Server/
# Restore and publish for linux-x64 only (the runtime image is Ubuntu on x64): the Typst library comes as one native package per platform, and a
# portable publish would copy the native library of every platform into the image. --self-contained false keeps using the ASP.NET Core runtime
# of the base image.
RUN dotnet restore src/Cv.Server/Cv.Server.csproj -r linux-x64
COPY src/Cv.Server ./src/Cv.Server
RUN dotnet publish src/Cv.Server/Cv.Server.csproj -c Release -r linux-x64 --self-contained false -o /app --no-restore -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
# Version of the built commit: APP_VERSION = line 1 of version.txt (v2026.11.12), APP_VERSION_DETAIL = line 2 (the build id with the two
# counters). The app turns them into the readable form together with the channel ("release", "beta", "nightly"; "dev" for a local build).
# IMAGE_TAG is the technical tag (no spaces or parentheses) and becomes the OCI version label; empty = APP_VERSION.
# APP_TITLE, APP_COMPANY and REPOSITORY come from branding.json (name, company, repository): the release workflow and start.ps1 pass them. The
# defaults only serve a plain "docker build"; a test keeps them equal to branding.json.
ARG APP_VERSION=v0.0.0
ARG APP_VERSION_DETAIL=
ARG APP_CHANNEL=release
ARG APP_TITLE=App
ARG APP_COMPANY="SushiFlux"
ARG REPOSITORY=sushiflux/Vitafolio
ARG IMAGE_TAG=
ARG VCS_REF=unknown
ARG BUILD_DATE=unknown
# The description is set here on purpose: without it the image inherits the one of the base image, which the package page would show
LABEL org.opencontainers.image.title="${APP_TITLE}" \
      org.opencontainers.image.description="${APP_TITLE} is a free, open-source app for writing job applications: a CV built from blocks, cover letters, attachments, PDF and Word export and an application tracker." \
      org.opencontainers.image.version="${IMAGE_TAG:-$APP_VERSION}" \
      org.opencontainers.image.source="https://github.com/${REPOSITORY}" \
      org.opencontainers.image.created="${BUILD_DATE}" \
      org.opencontainers.image.revision="${VCS_REF}" \
      org.opencontainers.image.licenses="AGPL-3.0-only" \
      org.opencontainers.image.vendor="${APP_COMPANY}"
WORKDIR /app
COPY --from=backend /app ./
COPY --from=frontend /src/frontend/dist ./wwwroot
# The customer changelogs of all three channels ("What's new" and the complete history read the one of the running channel)
COPY LICENSE THIRD-PARTY-NOTICES.md CHANGELOG.md CHANGELOG.beta.md CHANGELOG.nightly.md ./
# The manuals as HTML (read in the app, at the section of the page) and PDF (download); the sources are not part of the build context.
# The folder always exists, without the built manuals it is simply empty
COPY docs/handbuch ./docs/handbuch
# The entrypoint starts as root only to hand /data to PUID/PGID, then drops to that user (setpriv, util-linux) - the app never runs as
# root. Carriage returns are stripped in case of a CRLF checkout. tzdata makes the TZ variable work (backup schedule, activity log);
# the last check fails the build if a future base image no longer ships setpriv or the time zone database.
COPY deploy/docker-entrypoint.sh deploy/healthcheck.sh /usr/local/bin/
RUN sed -i 's/\r$//' /usr/local/bin/docker-entrypoint.sh /usr/local/bin/healthcheck.sh \
    && chmod 755 /usr/local/bin/docker-entrypoint.sh /usr/local/bin/healthcheck.sh \
    && printf '%s\n%s\n' "$APP_VERSION" "${APP_VERSION_DETAIL:-$APP_VERSION}" > /app/version.txt \
    && mkdir -p /data \
    && test -x /usr/bin/setpriv \
    && test -e /usr/share/zoneinfo/Europe/Berlin
# DOTNET_EnableDiagnostics=0: no diagnostic IPC sockets (dotnet-trace, dumps) in a production container
ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_EnableDiagnostics=0 \
    DATA_DIR=/data \
    APP_CHANNEL=${APP_CHANNEL} \
    PUID=99 \
    PGID=100
VOLUME /data
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=40s --retries=3 CMD ["/usr/local/bin/healthcheck.sh"]
ENTRYPOINT ["/usr/local/bin/docker-entrypoint.sh"]
