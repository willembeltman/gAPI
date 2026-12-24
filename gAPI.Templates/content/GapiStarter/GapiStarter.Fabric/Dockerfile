FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish "GapiStarter.Fabric/GapiStarter.Fabric.csproj" -c Release -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app
COPY --from=build /out .
USER 1654
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
EXPOSE 18757 18758
ENTRYPOINT ["dotnet", "GapiStarter.Fabric.dll"]
