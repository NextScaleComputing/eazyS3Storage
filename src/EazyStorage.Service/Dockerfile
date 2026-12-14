# See https://aka.ms/customizecontainer to learn how to customize your debug container and how Visual Studio uses this Dockerfile to build your images for faster debugging.

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
USER root
WORKDIR /app
RUN mkdir -p /app/data && chown app:app /app/data
USER app



# This stage is used to build the service project
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /repo
COPY ["src/EazyStorage.Service/EazyStorage.Service.csproj", "src/EazyStorage.Service/"]
COPY ["src/EazyStorage/EazyStorage.csproj", "src/EazyStorage/"]
RUN dotnet restore "./src/EazyStorage.Service/EazyStorage.Service.csproj"
COPY . .
WORKDIR "/repo/src/EazyStorage.Service"
RUN dotnet build "./EazyStorage.Service.csproj" -c $BUILD_CONFIGURATION -o /app/build

# This stage is used to publish the service project to be copied to the final stage
FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./EazyStorage.Service.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

# This stage is used in production or when running from VS in regular mode (Default when not using the Debug configuration)
FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "EazyStorage.Service.dll"]
