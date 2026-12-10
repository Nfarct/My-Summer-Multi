# Сборка в два этапа: сначала SDK, потом публикация сервера.
# mcr.microsoft.com/dotnet/*:8.0 основаны на Debian 12 (bookworm).
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Кэшируем restore отдельно от исходников
COPY MscMp.Shared/MscMp.Shared.csproj MscMp.Shared/
COPY MscMp.Server/MscMp.Server.csproj MscMp.Server/
RUN dotnet restore MscMp.Server/MscMp.Server.csproj

COPY MscMp.Shared/ MscMp.Shared/
COPY MscMp.Server/ MscMp.Server/
RUN dotnet publish MscMp.Server/MscMp.Server.csproj -c Release -o /app/publish \
    --no-restore /p:UseAppHost=false


FROM mcr.microsoft.com/dotnet/runtime:8.0 AS runtime
WORKDIR /app

# Не root
RUN useradd -m -u 1000 mscmp && mkdir -p /app/data && chown -R mscmp:mscmp /app
USER mscmp

COPY --from=build /app/publish .

# TCP — события/сейв, UDP — состояния игроков/техники
EXPOSE 17877/tcp 17878/udp

VOLUME ["/app/data"]

ENV MSCMP_TCP_PORT=17877 \
    MSCMP_UDP_PORT=17878 \
    MSCMP_PASSWORD="" \
    MSCMP_WORLD=world \
    MSCMP_DATA=/app/data

ENTRYPOINT ["dotnet", "/app/MscMp.Server.dll", \
    "--data", "/app/data", \
    "--world", "world"]
