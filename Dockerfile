FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY SymlinkManager/SymlinkManager.csproj SymlinkManager/
RUN dotnet restore SymlinkManager/SymlinkManager.csproj
COPY SymlinkManager/ SymlinkManager/
RUN dotnet publish SymlinkManager/SymlinkManager.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV SOURCE_DIR=/data/source \
    LIBRARY_DIR=/data/library \
    DATA_DIR=/config \
    ASPNETCORE_URLS=http://+:8765
VOLUME /config
EXPOSE 8765
# The aspnet image has no curl/wget, so probe the unauthenticated /api/auth/status endpoint via bash.
HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 \
    CMD bash -c 'exec 3<>/dev/tcp/127.0.0.1/8765 && printf "GET /api/auth/status HTTP/1.0\r\nHost: localhost\r\n\r\n" >&3 && head -n1 <&3 | grep -q " 200 "'
ENTRYPOINT ["dotnet", "SymlinkManager.dll"]
