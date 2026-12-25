FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /source
COPY src/VyshMarket.Messaging/ src/VyshMarket.Messaging/
COPY src/VyshMarket.Payments/ src/VyshMarket.Payments/
RUN dotnet publish src/VyshMarket.Payments -c Release -o /publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /publish/ ./
RUN mkdir /data && chown app:app /data
ENV DataDirectory=/data
USER app
ENTRYPOINT ["dotnet", "VyshMarket.Payments.dll"]
