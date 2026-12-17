$ErrorActionPreference = "Stop"

Write-Host "Сборка и запуск Docker Compose"
docker compose up -d --build

try {
    docker compose ps

    Write-Host "`nЖурналы запуска:"
    docker compose logs --tail=30 server postgres

    Write-Host "`nОперации предметной области:"
    docker compose run --rm client dotnet Client.dll

    Write-Host "`nОстановка сервера:"
    docker compose stop server
    docker compose ps
    docker compose logs --tail=20 server

    Write-Host "`nПовторный запуск сервера:"
    docker compose start server
    Start-Sleep -Seconds 3
    docker compose ps
    docker compose logs --tail=20 server
}
finally {
    Write-Host "`nОстановка сценария демонстрации"
    docker compose stop
}
