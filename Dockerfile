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
ENTRYPOINT ["dotnet", "SymlinkManager.dll"]
