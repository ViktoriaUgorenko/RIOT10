FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY ["Server/Server.csproj", "Server/"]
RUN dotnet restore "Server/Server.csproj"

COPY . .
RUN dotnet publish "Server/Server.csproj" \
    --configuration Release \
    --output /app/publish \
    --no-restore \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

ENV FLOWER_DELIVERY_SERVER_PORT=5000
EXPOSE 5000

ENTRYPOINT ["dotnet", "Server.dll"]

