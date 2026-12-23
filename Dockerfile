# Single Dockerfile for Doubt Wall (ASP.NET Core + SignalR + SQLite + Semantic Kernel + PWA)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY DoubtWall.slnx ./
COPY src/DoubtWall.Api/DoubtWall.Api.csproj src/DoubtWall.Api/
COPY tests/DoubtWall.Tests/DoubtWall.Tests.csproj tests/DoubtWall.Tests/
RUN dotnet restore src/DoubtWall.Api/DoubtWall.Api.csproj

COPY . .
RUN dotnet publish src/DoubtWall.Api/DoubtWall.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

RUN mkdir -p /app/data
COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080
ENV ConnectionStrings__DefaultConnection="Data Source=/app/data/doubwall.db"

EXPOSE 8080

ENTRYPOINT ["dotnet", "DoubtWall.Api.dll"]
