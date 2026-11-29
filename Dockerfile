# syntax=docker/dockerfile:1

# ---------------------------------------------------------------------------
# Build stage
# ---------------------------------------------------------------------------
# The build runs on the builder's own platform: the published app is portable (no native host), so the arm64 image needs no emulation here.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG Channel=local
ARG BuildNumber=0
ARG BuildDate=
WORKDIR /src

# Restore first (better layer caching).
COPY ["global.json", "Directory.Build.props", "./"]
COPY ["src/MatGit/MatGit.csproj", "src/MatGit/"]
RUN dotnet restore "src/MatGit/MatGit.csproj"

COPY src src
# Fall back to today's date when BuildDate is not supplied, so the version never ends in "-".
RUN BUILD_DATE="${BuildDate:-$(date -u +%Y%m%d)}" && \
    dotnet publish "src/MatGit/MatGit.csproj" \
    -c Release -o /app/publish --no-restore \
    -p:UseAppHost=false \
    -p:Channel=$Channel -p:BuildNumber=$BuildNumber -p:BuildDate=$BUILD_DATE

# ---------------------------------------------------------------------------
# Runtime stage (ASP.NET Core base image)
# ---------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime

LABEL org.opencontainers.image.title="MatGit" \
      org.opencontainers.image.description="Git-Server: Repositories, Issues, Pull Requests und Organisationen (eine Alternative zu Gitea)" \
      org.opencontainers.image.source="https://github.com/Real-TTX/MatGit"

# git does the work of the repositories (the smart HTTP protocol, merges, archives); OpenSSH's server carries git over SSH (MatGit starts sshd itself, as its
# own user, on port 7022). The host keys the package makes here are removed: every installation makes its own, in the volume. The user "git" of the SSH
# addresses (ssh://git@host:7022/...) is the user of the app under a second name (the same id, no password), so sshd, which runs as that user, may sign it in.
RUN apt-get update \
    && apt-get install -y --no-install-recommends git openssh-server \
    && rm -f /etc/ssh/ssh_host_* \
    && useradd --non-unique --uid "$APP_UID" --gid "$APP_UID" --no-create-home --home-dir /data/ssh --shell /bin/sh git \
    && usermod --password '*' git \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app

ENV ASPNETCORE_URLS=http://+:7084 \
    HTTP_PORTS="" \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_gcServer=0 \
    TZ=Europe/Berlin

# 7084: the web and git over HTTP; 7022: git over SSH.
EXPOSE 7084 7022

COPY --from=build /app/publish .

# One volume for what the app keeps in files: the keys that protect the sessions, the repositories (a bare repository each, named after its id) and the SSH
# server (its host keys and settings). The database is the other container.
RUN mkdir -p /data/keys /data/repositories /data/ssh && chmod 700 /data/ssh && chown -R $APP_UID:$APP_UID /data
VOLUME /data
USER $APP_UID

# The app checks itself on /api/health (200 for ok and degraded, 503 for down), so the image needs no curl.
HEALTHCHECK --interval=30s --timeout=8s --start-period=30s --retries=3 \
    CMD ["dotnet", "MatGit.dll", "--healthcheck"]

ENTRYPOINT ["dotnet", "MatGit.dll"]
