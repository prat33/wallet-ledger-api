# Build stage: restore first (cached until a .csproj changes), then publish.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json Directory.Build.props ./
COPY src/Wallet.Domain/Wallet.Domain.csproj src/Wallet.Domain/
COPY src/Wallet.Application/Wallet.Application.csproj src/Wallet.Application/
COPY src/Wallet.Infrastructure/Wallet.Infrastructure.csproj src/Wallet.Infrastructure/
COPY src/Wallet.Api/Wallet.Api.csproj src/Wallet.Api/
RUN dotnet restore src/Wallet.Api/Wallet.Api.csproj

COPY src/ src/
RUN dotnet publish src/Wallet.Api/Wallet.Api.csproj -c Release -o /app --no-restore

# Runtime stage: ASP.NET runtime only (no SDK), running as the image's non-root user.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Wallet.Api.dll"]
