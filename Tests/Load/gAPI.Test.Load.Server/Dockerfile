FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish Tests/Load/gAPI.Test.Load.Server/gAPI.Test.Load.Server.csproj -c Release -o /out/server -p:UseAppHost=false && \
    dotnet publish Example/gAPI.Example.Fabric/gAPI.Example.Fabric.csproj -c Release -o /out/fabric -p:UseAppHost=false && \
    dotnet publish Tests/Load/gAPI.Test.Load.Worker/gAPI.Test.Load.Worker.csproj -c Release -o /out/worker -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0
COPY --from=build /out /opt/gapi
USER $APP_UID
