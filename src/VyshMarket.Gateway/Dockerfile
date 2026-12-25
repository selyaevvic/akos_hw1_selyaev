FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /source
COPY src/VyshMarket.Gateway/ src/VyshMarket.Gateway/
RUN dotnet publish src/VyshMarket.Gateway -c Release -o /publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /publish/ ./
USER app
ENTRYPOINT ["dotnet", "VyshMarket.Gateway.dll"]
