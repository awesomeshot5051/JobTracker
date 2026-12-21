# syntax=docker/dockerfile:1
# Build stage: restore first (cached while the project files are unchanged), then publish.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY .editorconfig global.json Directory.Build.props Directory.Packages.props ./
COPY src/JobTracker.Data/JobTracker.Data.csproj src/JobTracker.Data/
COPY src/JobTracker.Application/JobTracker.Application.csproj src/JobTracker.Application/
COPY src/JobTracker.Web/JobTracker.Web.csproj src/JobTracker.Web/
RUN dotnet restore src/JobTracker.Web/JobTracker.Web.csproj
COPY src/ src/
RUN dotnet publish src/JobTracker.Web/JobTracker.Web.csproj -c Release -o /app --no-restore -p:UseAppHost=false

# Runtime stage: the ASP.NET image, running as its built-in non-root user.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .

# Data Protection keys (they sign sign-in cookies) live on a volume, so restarts keep everyone signed in.
RUN mkdir -p /var/lib/jobtracker/keys && chown -R app:app /var/lib/jobtracker
VOLUME /var/lib/jobtracker/keys

ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DataProtection__KeysPath=/var/lib/jobtracker/keys
EXPOSE 8080
USER app

# No curl in the base image, so probe with bash's built-in TCP support.
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --retries=3 \
  CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /healthz HTTP/1.0\\r\\nHost: localhost\\r\\n\\r\\n' >&3 && head -n1 <&3 | grep -q ' 200 '"]

ENTRYPOINT ["dotnet", "JobTracker.Web.dll"]
