# NoteHawk Server — docker build -f server/Dockerfile -t notehawk-server .   (from the repository root)
# The build runs on the machine's own platform; the output is portable .NET, so one build serves x64 and ARM64 images.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY server/NoteHawk.Sync/NoteHawk.Sync.csproj server/NoteHawk.Sync/
COPY server/NoteHawk.Server/NoteHawk.Server.csproj server/NoteHawk.Server/
RUN dotnet restore server/NoteHawk.Server/NoteHawk.Server.csproj
COPY server/ server/
COPY assets/notehawk.ico assets/
RUN dotnet publish server/NoteHawk.Server/NoteHawk.Server.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0
LABEL org.opencontainers.image.title="NoteHawk Server" \
      org.opencontainers.image.description="Self-hosted, end-to-end encrypted sync and sharing server for NoteHawk notes, with a web panel." \
      org.opencontainers.image.vendor="Bytehawk Studio" \
      org.opencontainers.image.source="https://github.com/adamglassner/notehawk"
WORKDIR /app
COPY --from=build /app .
ENV NH_DATA=/data NH_PORT=8686
VOLUME /data
EXPOSE 8686
HEALTHCHECK --interval=30s --timeout=5s --start-period=15s CMD ["dotnet", "NoteHawkServer.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "NoteHawkServer.dll"]
