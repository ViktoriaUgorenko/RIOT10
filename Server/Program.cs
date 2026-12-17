using ServerApp;
using Npgsql;
using System.Net.Sockets;

Console.OutputEncoding = System.Text.Encoding.UTF8;

const int defaultPort = 5000;
string? portValue = Environment.GetEnvironmentVariable("FLOWER_DELIVERY_SERVER_PORT");
int port = int.TryParse(portValue, out int configuredPort) &&
           configuredPort is > 0 and <= 65535
    ? configuredPort
    : defaultPort;

// Чтение режима работы приложения из переменной окружения
string? appMode = Environment.GetEnvironmentVariable("APP_MODE");
Console.WriteLine($"APP_MODE: {appMode ?? "не указан"}");

BusinessLogic businessLogic;
string? connectionString =
    Environment.GetEnvironmentVariable("FLOWER_DELIVERY_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("задайте строку подключения в переменной FLOWER_DELIVERY_CONNECTION_STRING");
    Environment.ExitCode = 1;
    return;
}

// Retry logic for database connection with exponential backoff
const int maxRetries = 10;
const int initialDelayMs = 1000;
const int maxDelayMs = 30000;

businessLogic = null!;
for (int attempt = 0; attempt < maxRetries; attempt++)
{
    try
    {
        businessLogic = new BusinessLogic(
            connectionString, "flower_delivery", deleteSchemaOnDispose: false);
        break; // Success - exit retry loop
    }
    catch (Exception ex) when (
        ex is NpgsqlException or IOException or SocketException or InvalidOperationException)
    {
        int delay = Math.Min(initialDelayMs * (int)Math.Pow(2, attempt), maxDelayMs);
        Console.WriteLine($"попытка подключения {attempt + 1}/{maxRetries} не удалась: {ex.Message}");
        
        if (attempt < maxRetries - 1)
        {
            Console.WriteLine($"повторная попытка через {delay / 1000} сек...");
            await Task.Delay(delay);
        }
        else
        {
            Console.Error.WriteLine($"не удалось подключиться к базе данных после {maxRetries} попыток");
            Environment.ExitCode = 1;
            return;
        }
    }
}

using (businessLogic)
{
    var requestHandler = new RequestHandler(businessLogic);
    var server = new Server(port, requestHandler);

    Console.WriteLine("сервер системы заказа и доставки цветов");
    Console.WriteLine("для остановки нажмите Ctrl+C");

    await server.StartAsync();
}
