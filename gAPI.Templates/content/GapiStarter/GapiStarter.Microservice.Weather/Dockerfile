FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish "GapiStarter.Microservice.Weather/GapiStarter.Microservice.Weather.csproj" -c Release -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:11.0 AS final
WORKDIR /app
COPY --from=build /out .
USER 1654
ENTRYPOINT ["dotnet", "GapiStarter.Microservice.Weather.dll"]
