# Build context: repository root  →  docker build -f backend/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY backend/ ./backend/
RUN dotnet publish backend/src/Timetable.Api/Timetable.Api.csproj -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app/publish ./
COPY data/ ./data/
ENV ASPNETCORE_URLS=http://+:8080 \
    Timetable__DataDirectory=/app/data
EXPOSE 8080
ENTRYPOINT ["dotnet", "Timetable.Api.dll"]
