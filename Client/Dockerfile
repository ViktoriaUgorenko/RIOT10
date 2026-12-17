FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY ["Client/Client.csproj", "Client/"]
RUN dotnet restore "Client/Client.csproj"

COPY . .
RUN dotnet publish "Client/Client.csproj" \
    --configuration Release \
    --output /app/publish \
    --no-restore \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

ENV FLOWER_DELIVERY_SERVER_HOST=server
ENV FLOWER_DELIVERY_SERVER_PORT=5000

ENTRYPOINT ["dotnet", "Client.dll"]

