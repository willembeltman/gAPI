FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish "GapiStarter.App.Blazor.WebAssembly/GapiStarter.App.Blazor.WebAssembly.csproj" -c Release -o /out

FROM nginx:stable-alpine AS final
COPY --from=build /out/wwwroot /usr/share/nginx/html
COPY GapiStarter.App.Blazor.WebAssembly/nginx.conf /etc/nginx/conf.d/default.conf
EXPOSE 8080
