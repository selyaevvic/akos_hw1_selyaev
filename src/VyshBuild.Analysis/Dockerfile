FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /source
COPY src/VyshBuild.Contracts/ src/VyshBuild.Contracts/
COPY src/VyshBuild.Analysis/ src/VyshBuild.Analysis/
RUN dotnet publish src/VyshBuild.Analysis -c Release -o /publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
RUN mkdir /data && chown app:app /data
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER app
COPY --from=build /publish/ ./
ENTRYPOINT ["dotnet", "VyshBuild.Analysis.dll"]
