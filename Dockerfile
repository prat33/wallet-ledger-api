# One Dockerfile, three images. Pick one with --target api | worker | fakebank.

# Build stage: restore first (cached until a .csproj changes), then publish every app.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json Directory.Build.props ./
COPY src/Wallet.Domain/Wallet.Domain.csproj src/Wallet.Domain/
COPY src/Wallet.Application/Wallet.Application.csproj src/Wallet.Application/
COPY src/Wallet.Infrastructure/Wallet.Infrastructure.csproj src/Wallet.Infrastructure/
COPY src/Wallet.Api/Wallet.Api.csproj src/Wallet.Api/
COPY src/Wallet.Worker/Wallet.Worker.csproj src/Wallet.Worker/
COPY src/Wallet.FakeBank/Wallet.FakeBank.csproj src/Wallet.FakeBank/
RUN dotnet restore src/Wallet.Api/Wallet.Api.csproj \
 && dotnet restore src/Wallet.Worker/Wallet.Worker.csproj \
 && dotnet restore src/Wallet.FakeBank/Wallet.FakeBank.csproj

COPY src/ src/
RUN dotnet publish src/Wallet.Api/Wallet.Api.csproj -c Release -o /out/api --no-restore \
 && dotnet publish src/Wallet.Worker/Wallet.Worker.csproj -c Release -o /out/worker --no-restore \
 && dotnet publish src/Wallet.FakeBank/Wallet.FakeBank.csproj -c Release -o /out/fakebank --no-restore

# Runtime images: runtime only (no SDK), running as the image's non-root user.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS fakebank
WORKDIR /app
COPY --from=build /out/fakebank .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Wallet.FakeBank.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS worker
WORKDIR /app
COPY --from=build /out/worker .
USER $APP_UID
ENTRYPOINT ["dotnet", "Wallet.Worker.dll"]

# Last stage = default target, so a plain "docker build ." still produces the API.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
WORKDIR /app
COPY --from=build /out/api .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Wallet.Api.dll"]
