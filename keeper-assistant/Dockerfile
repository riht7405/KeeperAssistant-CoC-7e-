# Ассистент Хранителя — образ для self-hosted запуска (ТЗ п. 9.5).
# В контейнере приложение работает framework-dependent (образ ~120 МБ вместо 82 МБ
# self-contained каталога); данные — в томе /data.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY KeeperAssistant.slnx ./
COPY Directory.Build.props ./
COPY src/KeeperAssistant.Domain/KeeperAssistant.Domain.csproj src/KeeperAssistant.Domain/
COPY src/KeeperAssistant.Contracts/KeeperAssistant.Contracts.csproj src/KeeperAssistant.Contracts/
COPY src/KeeperAssistant.Infrastructure/KeeperAssistant.Infrastructure.csproj src/KeeperAssistant.Infrastructure/
COPY src/KeeperAssistant.Web.Client/KeeperAssistant.Web.Client.csproj src/KeeperAssistant.Web.Client/
COPY src/KeeperAssistant.Web/KeeperAssistant.Web.csproj src/KeeperAssistant.Web/
COPY tests/KeeperAssistant.Tests/KeeperAssistant.Tests.csproj tests/KeeperAssistant.Tests/
RUN dotnet restore

COPY . .
RUN dotnet publish src/KeeperAssistant.Web -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

ENV ASPNETCORE_URLS=http://0.0.0.0:8080 \
    KEEPER_DATA_DIR=/data

COPY --from=build /app/publish .
VOLUME /data
EXPOSE 8080

ENTRYPOINT ["dotnet", "KeeperAssistant.Web.dll"]
