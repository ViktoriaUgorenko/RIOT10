using ClientApp;

string host = Environment.GetEnvironmentVariable("FLOWER_DELIVERY_SERVER_HOST")
    ?? "127.0.0.1";
string? portValue = Environment.GetEnvironmentVariable("FLOWER_DELIVERY_SERVER_PORT");
int port = int.TryParse(portValue, out int configuredPort) &&
           configuredPort is > 0 and <= 65535
    ? configuredPort
    : 5000;

var client = new Client(host, port);
var requestBuilder = new RequestBuilder();

Console.OutputEncoding = System.Text.Encoding.UTF8;

TimeSpan clockOffset = TimeSpan.FromSeconds(7);

while (true)
{
    Console.WriteLine();
    Console.WriteLine("ЗАКАЗ И ДОСТАВКА ЦВЕТОВ");
    Console.WriteLine("1. CreateOrder — создать заказ");
    Console.WriteLine("2. CustomizeBouquet — настроить букет");
    Console.WriteLine("3. AssignFlorist — назначить флориста");
    Console.WriteLine("4. ArrangeDelivery — организовать доставку");
    Console.WriteLine("5. ReserveBouquet — забронировать букет «Ромашки» (эксперимент с Race Condition)");
    Console.WriteLine("6. GetStock — остатки всех букетов на складе");
    Console.WriteLine("7. SlowOperation — медленная операция (10 секунд, эксперимент с параллелизмом)");
    Console.WriteLine("8. ShowLocalTime — показать локальное время клиента");
    Console.WriteLine("9. GetServerTime — получить время сервера");
    Console.WriteLine("10. SyncTime — синхронизировать время с сервером (с учётом RTT)");
    Console.WriteLine("11. SetClockOffset — установить смещение часов");
    Console.WriteLine("12. PlaceOrder — создать заказ и уменьшить остаток в транзакции");
    Console.WriteLine("13. PlaceOrderWithoutTransaction — эксперимент без транзакции");
    Console.WriteLine("14. GetOrders — прочитать заказы из базы данных");
    Console.WriteLine("15. RunConcurrentReservations — два параллельных запроса ReserveBouquet");
    Console.WriteLine("16. SetStock — добавить букет или установить его остаток");
    Console.WriteLine("17. GetReplicationStatus — состояние и остатки Primary и Replica");
    Console.WriteLine("18. Fail Primary — смоделировать отказ основного экземпляра");
    Console.WriteLine("20. Recover Primary — восстановить основной экземпляр");
    Console.WriteLine("21. GetPubSubStatus — состояние Broker и Subscriber");
    Console.WriteLine("22. GetPubSubLogs — журнал событий и доставки");
    Console.WriteLine("23. Fail Broker-1 — проверить резервный Broker-2");
    Console.WriteLine("24. Recover Broker-1");
    Console.WriteLine("25. Fail FloristService — оставить события в очереди");
    Console.WriteLine("26. Recover FloristService");
    Console.WriteLine("27. RetryPendingEvents — повторить доставку");
    Console.WriteLine("28. RegisterSubscriber — добавить Subscriber для OrderCreated");
    Console.WriteLine("29. RunConcurrentOrders — два одновременных клиента");
    Console.WriteLine("30. CreateDemoOrder — автоматически создать тестовый заказ");
    Console.WriteLine("31. GetConsensusStatus — состояние пяти узлов");
    Console.WriteLine("32. ElectConsensusLeader — выбрать лидера");
    Console.WriteLine("33. SetConsensusNodeAvailability — отказ/восстановление узла");
    Console.WriteLine("34. CheckConsensusHeartbeat — проверить heartbeat");
    Console.WriteLine("35. SetConsensusVote — настроить голос YES/NO");
    Console.WriteLine("36. ProposeOrderStatus — предложить состояние заказа");
    Console.WriteLine("37. GetConsensusLogs — журнал выборов и консенсуса");
    Console.WriteLine("0. Выход");
    Console.Write("выберите операцию: ");

    string? choice = Console.ReadLine();

    if (choice == "0")
        break;

    if (choice == "15")
    {
        try
        {
            await RunConcurrentReservationsAsync(client);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"\nошибка: {ex.Message}");
        }

        continue;
    }

    if (choice == "29")
    {
        try
        {
            await RunConcurrentOrderRequestsAsync(client);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"\nошибка: {ex.Message}");
        }

        continue;
    }

    string? requestJson = choice switch
    {
        "1" => requestBuilder.BuildCreateOrder(),
        "2" => requestBuilder.BuildCustomizeBouquet(),
        "3" => await BuildAssignFloristRequestAsync(client, requestBuilder),
        "4" => requestBuilder.BuildArrangeDelivery(),
        "5" => requestBuilder.BuildReserveBouquet(),
        "6" => "{\"operation\":\"GetStock\",\"data\":{}}",
        "7" => "{\"operation\":\"SlowOperation\",\"data\":{}}",
        "8" => await ShowLocalTimeAsync(client, clockOffset),
        "9" => await GetServerTimeAsync(client),
        "10" => await SyncTimeAsync(client, clockOffset),
        "11" => await SetClockOffsetAsync(),
        "12" => requestBuilder.BuildPlaceOrder(useTransaction: true),
        "13" => requestBuilder.BuildPlaceOrder(useTransaction: false),
        "14" => "{\"operation\":\"GetOrders\",\"data\":{}}",
        "16" => requestBuilder.BuildSetStock(),
        "17" => "{\"operation\":\"GetReplicationStatus\",\"data\":{}}",
        "18" => "{\"operation\":\"SetInstanceAvailability\",\"data\":{\"instance\":\"Primary\",\"available\":false}}",
        "20" => "{\"operation\":\"SetInstanceAvailability\",\"data\":{\"instance\":\"Primary\",\"available\":true}}",
        "21" => "{\"operation\":\"GetPubSubStatus\",\"data\":{}}",
        "22" => "{\"operation\":\"GetPubSubLogs\",\"data\":{\"includeAll\":true,\"includeSubscriptions\":false}}",
        "23" => "{\"operation\":\"SetPubSubAvailability\",\"data\":{\"component\":\"Broker-1\",\"available\":false}}",
        "24" => "{\"operation\":\"SetPubSubAvailability\",\"data\":{\"component\":\"Broker-1\",\"available\":true}}",
        "25" => "{\"operation\":\"SetPubSubAvailability\",\"data\":{\"component\":\"FloristService\",\"available\":false}}",
        "26" => "{\"operation\":\"SetPubSubAvailability\",\"data\":{\"component\":\"FloristService\",\"available\":true}}",
        "27" => "{\"operation\":\"RetryPendingEvents\",\"data\":{}}",
        "28" => BuildRegisterSubscriberRequest(),
        "30" => BuildAutomaticOrderRequest(),
        "31" => "{\"operation\":\"GetConsensusStatus\",\"data\":{}}",
        "32" => "{\"operation\":\"ElectConsensusLeader\",\"data\":{}}",
        "33" => BuildSetConsensusAvailabilityRequest(),
        "34" => BuildConsensusHeartbeatRequest(),
        "35" => BuildConsensusVoteRequest(),
        "36" => BuildOrderStatusProposalRequest(),
        "37" => "{\"operation\":\"GetConsensusLogs\",\"data\":{\"includeAll\":true}}",
        _ => null
    };

    if (requestJson is null)
    {
        Console.WriteLine("некорректный пункт меню");
        continue;
    }
    
    if (choice == "8" || choice == "9" || choice == "10" || choice == "11")
        continue;

    try
    {
        string response = await client.SendRequestAsync(requestJson);
        Console.WriteLine("\nответ сервера:");
        if (choice == "21")
            PrintPubSubStatus(response);
        else if (choice == "22")
            PrintPubSubLogs(response);
        else if (choice == "31")
            PrintConsensusStatus(response);
        else if (choice == "37")
            PrintConsensusLogs(response);
        else
            Console.WriteLine(response);
    }
    catch (ServerUnavailableException ex)
    {
        Console.WriteLine($"\nошибка: {ex.Message}");
    }
    catch (NetworkException ex)
    {
        Console.WriteLine($"\nошибка сетевого взаимодействия: {ex.Message}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"\nнепредвиденная ошибка: {ex.Message}");
    }
}

Console.WriteLine("клиент завершил работу");

static void PrintPubSubLogs(string response)
{
    using System.Text.Json.JsonDocument document =
        System.Text.Json.JsonDocument.Parse(response);
    System.Text.Json.JsonElement root = document.RootElement;

    if (!root.GetProperty("success").GetBoolean())
    {
        Console.WriteLine(root.GetProperty("error").GetString());
        return;
    }

    System.Text.Json.JsonElement data = root.GetProperty("data");
    int total = data.GetProperty("total").GetInt32();
    int returned = data.GetProperty("returned").GetInt32();
    Console.WriteLine($"Показано записей: {returned} из {total}");

    foreach (System.Text.Json.JsonElement entry in data.GetProperty("logs").EnumerateArray())
    {
        string timestamp = entry.GetProperty("timestamp").GetString()!;
        int clientId = entry.GetProperty("ClientId").GetInt32();
        string eventId = entry.GetProperty("EventId").GetString() ?? "";
        string eventType = entry.GetProperty("EventType").GetString() ?? "";
        string component = entry.GetProperty("Component").GetString() ?? "";
        string result = entry.GetProperty("Result").GetString() ?? "";
        string details = entry.GetProperty("Details").GetString() ?? "";

        Console.WriteLine(
            $"[{timestamp}] Client {clientId} | {eventType} | " +
            $"{component} | {result} | {details}" +
            (string.IsNullOrEmpty(eventId) ? "" : $" | Event {eventId}"));
    }
}

static void PrintConsensusStatus(string response)
{
    using System.Text.Json.JsonDocument document =
        System.Text.Json.JsonDocument.Parse(response);
    System.Text.Json.JsonElement root = document.RootElement;
    if (!root.GetProperty("success").GetBoolean())
    {
        Console.WriteLine(root.GetProperty("error").GetString());
        return;
    }

    System.Text.Json.JsonElement data = root.GetProperty("data");
    Console.WriteLine(
        $"Лидер: {data.GetProperty("leaderId").ToString()}; " +
        $"доступно узлов: {data.GetProperty("availableNodes").GetInt32()}; " +
        $"большинство: {data.GetProperty("majority").GetInt32()}");
    foreach (System.Text.Json.JsonElement node in data.GetProperty("nodes").EnumerateArray())
    {
        string peers = string.Join(", ", node.GetProperty("peerIds")
            .EnumerateArray().Select(peer => peer.GetInt32()));
        Console.WriteLine(
            $"Node {node.GetProperty("id").GetInt32()} — " +
            $"{node.GetProperty("state").GetString()} / {node.GetProperty("role").GetString()}; " +
            $"соседи: {peers}");
    }
}

static void PrintConsensusLogs(string response)
{
    using System.Text.Json.JsonDocument document =
        System.Text.Json.JsonDocument.Parse(response);
    System.Text.Json.JsonElement root = document.RootElement;
    if (!root.GetProperty("success").GetBoolean())
    {
        Console.WriteLine(root.GetProperty("error").GetString());
        return;
    }

    System.Text.Json.JsonElement data = root.GetProperty("data");
    Console.WriteLine($"Записей журнала: {data.GetProperty("returned").GetInt32()}");
    foreach (System.Text.Json.JsonElement entry in data.GetProperty("logs").EnumerateArray())
    {
        string timestamp = entry.GetProperty("timestamp").GetString() ?? "";
        string node = entry.GetProperty("nodeId").ValueKind == System.Text.Json.JsonValueKind.Null
            ? ""
            : $"Node {entry.GetProperty("nodeId").GetInt32()} ";
        Console.WriteLine(
            $"[{timestamp}] {node}{entry.GetProperty("action").GetString()}: " +
            entry.GetProperty("details").GetString());
    }
}

static string BuildSetConsensusAvailabilityRequest()
{
    int nodeId = ReadConsensusNodeId();
    bool available = ReadYesNo("Узел доступен? (y/n): ");
    return System.Text.Json.JsonSerializer.Serialize(new
    {
        operation = "SetConsensusNodeAvailability",
        data = new { nodeId, available }
    });
}

static string BuildConsensusHeartbeatRequest()
{
    int sourceNodeId = ReadConsensusNodeId("ID узла-отправителя: ");
    int targetNodeId = ReadConsensusNodeId("ID проверяемого узла: ");
    return System.Text.Json.JsonSerializer.Serialize(new
    {
        operation = "CheckConsensusHeartbeat",
        data = new { sourceNodeId, targetNodeId }
    });
}

static string BuildConsensusVoteRequest()
{
    int nodeId = ReadConsensusNodeId();
    bool voteYes = ReadYesNo("Голосовать YES? (y/n): ");
    return System.Text.Json.JsonSerializer.Serialize(new
    {
        operation = "SetConsensusVote",
        data = new { nodeId, voteYes }
    });
}

static string BuildOrderStatusProposalRequest()
{
    Console.Write("Введите предлагаемое состояние заказа: ");
    string orderStatus = Console.ReadLine()?.Trim() ?? "";
    return System.Text.Json.JsonSerializer.Serialize(new
    {
        operation = "ProposeOrderStatus",
        data = new { orderStatus }
    });
}

static int ReadConsensusNodeId(string prompt = "ID узла (1–5): ")
{
    while (true)
    {
        Console.Write(prompt);
        if (int.TryParse(Console.ReadLine(), out int nodeId))
            return nodeId;
        Console.WriteLine("Введите целое число.");
    }
}

static bool ReadYesNo(string prompt)
{
    while (true)
    {
        Console.Write(prompt);
        string? value = Console.ReadLine()?.Trim().ToLowerInvariant();
        if (value is "y" or "yes" or "д" or "да")
            return true;
        if (value is "n" or "no" or "н" or "нет")
            return false;
        Console.WriteLine("Введите y или n.");
    }
}

// показывает отдельно состояние Broker, число событий в очереди и статистику подписчиков
static void PrintPubSubStatus(string response)
{
    using System.Text.Json.JsonDocument document =
        System.Text.Json.JsonDocument.Parse(response);
    System.Text.Json.JsonElement root = document.RootElement;

    if (!root.GetProperty("success").GetBoolean())
    {
        Console.WriteLine(root.GetProperty("error").GetString());
        return;
    }

    System.Text.Json.JsonElement data = root.GetProperty("data");
    System.Text.Json.JsonElement brokers = data.GetProperty("brokers");
    System.Text.Json.JsonElement subscribers = data.GetProperty("subscribers");

    Console.WriteLine("Pub/Sub status");
    Console.WriteLine($"Brokers ({brokers.GetArrayLength()}):");
    foreach (System.Text.Json.JsonElement broker in brokers.EnumerateArray())
    {
        string availability = broker.GetProperty("available").GetBoolean()
            ? "AVAILABLE"
            : "UNAVAILABLE";
        Console.WriteLine(
            $"  {broker.GetProperty("name").GetString()} — {availability}; " +
            $"событий в очереди: {broker.GetProperty("pendingEvents").GetInt32()}");
    }

    Console.WriteLine($"Subscribers ({subscribers.GetArrayLength()}):");
    foreach (System.Text.Json.JsonElement subscriber in subscribers.EnumerateArray())
    {
        string availability = subscriber.GetProperty("available").GetBoolean()
            ? "AVAILABLE"
            : "UNAVAILABLE";
        string[] eventTypes = subscriber.GetProperty("eventTypes")
            .EnumerateArray()
            .Select(value => value.GetString() ?? "")
            .ToArray();
        string[] eventCounts = subscriber.GetProperty("eventCounts")
            .EnumerateObject()
            .Select(property => $"{property.Name}: {property.Value.GetInt32()}")
            .ToArray();

        Console.WriteLine(
            $"  {subscriber.GetProperty("name").GetString()} — {availability}; " +
            $"получено событий: {subscriber.GetProperty("receivedEvents").GetInt32()}");
        Console.WriteLine($"    Подписки: {string.Join(", ", eventTypes)}");
        Console.WriteLine(
            $"    Счетчики событий: {(eventCounts.Length == 0 ? "нет" : string.Join(", ", eventCounts))}");
    }
}

// новый Subscriber подписывается на OrderCreated; сервер регистрирует его на обоих Broker
static string BuildRegisterSubscriberRequest()
{
    string name;
    do
    {
        Console.Write("Введите имя нового Subscriber: ");
        name = Console.ReadLine()?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(name))
            Console.WriteLine("Имя не должно быть пустым.");
    }
    while (string.IsNullOrWhiteSpace(name));

    return System.Text.Json.JsonSerializer.Serialize(new
    {
        operation = "RegisterSubscriber",
        data = new { name, eventTypes = new[] { "OrderCreated" } }
    });
}

// формирует обычный CreateOrder: именно его успешная обработка публикует OrderCreated
static string BuildAutomaticOrderRequest()
{
    string scheduledAt = DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd HH:mm");
    return System.Text.Json.JsonSerializer.Serialize(new
    {
        operation = "CreateOrder",
        data = new
        {
            customerName = "Демо-клиент",
            bouquetName = "Ромашки",
            deliveryAddress = "Минск",
            scheduledAt
        }
    });
}

static async Task<string?> BuildAssignFloristRequestAsync(Client client, RequestBuilder requestBuilder)
{
    string floristsResponse = await client.SendRequestAsync(
        "{\"operation\":\"GetFlorists\",\"data\":{}}");

    using var responseJson = System.Text.Json.JsonDocument.Parse(floristsResponse);
    var root = responseJson.RootElement;

    if (!root.GetProperty("success").GetBoolean())
    {
        Console.WriteLine($"\nошибка: {root.GetProperty("error").GetString()}");
        return null;
    }

    List<string> floristNames = root.GetProperty("data").GetProperty("florists")
        .EnumerateArray()
        .Select(florist => florist.GetProperty("florist").GetString()!)
        .ToList();

    return requestBuilder.BuildAssignFlorist(floristNames);
}

static async Task<string?> ShowLocalTimeAsync(Client client, TimeSpan offset)
{
    DateTime localTime = DateTime.UtcNow + offset;
    DateTime actualTime = DateTime.UtcNow;
    
    Console.WriteLine($"\nЛокальное время клиента: {localTime:HH:mm:ss.fff}");
    Console.WriteLine($"Смещение часов: {offset.TotalSeconds:F0} секунд");
    Console.WriteLine($"Реальное время UTC: {actualTime:HH:mm:ss.fff}");
    
    return "";
}

static async Task<string?> GetServerTimeAsync(Client client)
{
    try
    {
        string response = await client.SendRequestAsync("{\"operation\":\"GetServerTime\",\"data\":{}}");
        
        using var json = System.Text.Json.JsonDocument.Parse(response);
        var root = json.RootElement;
        
        if (root.GetProperty("success").GetBoolean())
        {
            string serverTime = root.GetProperty("data").GetProperty("serverTime").GetString()!;
            Console.WriteLine($"\nВремя сервера: {serverTime}");
        }
        else
        {
            Console.WriteLine($"\nошибка: {root.GetProperty("error").GetString()}");
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"\nошибка: {ex.Message}");
    }
    
    return "";
}

static async Task<string?> SyncTimeAsync(Client client, TimeSpan offset)
{
    try
    {
        DateTime localTimeBefore = DateTime.UtcNow + offset;
        
        Console.WriteLine($"\nСинхронизация времени");
        Console.WriteLine($"Локальное время клиента: {localTimeBefore:HH:mm:ss.fff}");
        
        DateTime requestTime = DateTime.UtcNow;
        string response = await client.SendRequestAsync("{\"operation\":\"GetServerTime\",\"data\":{}}");
        DateTime responseTime = DateTime.UtcNow;
        
        TimeSpan rtt = responseTime - requestTime;
        
        using var json = System.Text.Json.JsonDocument.Parse(response);
        var root = json.RootElement;
        
        if (root.GetProperty("success").GetBoolean())
        {
            long serverTicks = root.GetProperty("data").GetProperty("serverTimeTicks").GetInt64();
            DateTime serverTime = new DateTime(serverTicks, DateTimeKind.Utc);
            
            TimeSpan estimatedNetworkDelay = TimeSpan.FromTicks(rtt.Ticks / 2);
            DateTime estimatedServerTimeAtClient = serverTime + estimatedNetworkDelay;
            
            TimeSpan calculatedOffset = estimatedServerTimeAtClient - localTimeBefore;
            
            DateTime correctedTime = localTimeBefore + calculatedOffset;
            
            Console.WriteLine($"Время сервера: {serverTime:HH:mm:ss.fff}");
            Console.WriteLine($"Время запроса: {requestTime:HH:mm:ss.fff}");
            Console.WriteLine($"Время ответа: {responseTime:HH:mm:ss.fff}");
            Console.WriteLine($"RTT: {rtt.TotalMilliseconds:F0} мс");
            Console.WriteLine($"Оценка задержки сети (RTT/2): {estimatedNetworkDelay.TotalMilliseconds:F0} мс");
            Console.WriteLine($"Вычисленная поправка: {calculatedOffset.TotalSeconds:F2} секунд");
            Console.WriteLine($"Скорректированное время: {correctedTime:HH:mm:ss.fff}");
            Console.WriteLine($"Разница до синхронизации: {offset.TotalSeconds:F0} секунд");
            Console.WriteLine($"Разница после синхронизации: {calculatedOffset.TotalSeconds:F2} секунд");
        }
        else
        {
            Console.WriteLine($"\nошибка: {root.GetProperty("error").GetString()}");
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"\nошибка: {ex.Message}");
    }
    
    return "";
}

static async Task<string?> SetClockOffsetAsync()
{
    Console.Write("Введите смещение часов в секундах: ");
    string? input = Console.ReadLine();
    
    if (int.TryParse(input, out int seconds))
    {
        Console.WriteLine($"Смещение установлено: {seconds} секунд");
    }
    else
    {
        Console.WriteLine("Некорректное значение");
    }
    
    return "";
}

static async Task RunConcurrentReservationsAsync(Client client)
{
    const string request = "{\"operation\":\"ReserveBouquet\",\"data\":{}}";
    Console.WriteLine("отправка двух почти одновременных запросов ReserveBouquet...");

    Task<string> firstRequest = client.SendRequestAsync(request);
    await Task.Delay(50);
    Task<string> secondRequest = client.SendRequestAsync(request);
    string[] responses = await Task.WhenAll(firstRequest, secondRequest);

    Console.WriteLine("клиент 1: " + responses[0]);
    Console.WriteLine("клиент 2: " + responses[1]);
}

static async Task RunConcurrentOrderRequestsAsync(Client client)
{
    string scheduledAt = DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd HH:mm");
    string firstRequest = System.Text.Json.JsonSerializer.Serialize(new
    {
        operation = "CreateOrder",
        data = new
        {
            customerName = "Параллельный клиент 1",
            bouquetName = "Ромашки",
            deliveryAddress = "Минск",
            scheduledAt
        }
    });
    string secondRequest = System.Text.Json.JsonSerializer.Serialize(new
    {
        operation = "CreateOrder",
        data = new
        {
            customerName = "Параллельный клиент 2",
            bouquetName = "Розы",
            deliveryAddress = "Гродно",
            scheduledAt
        }
    });

    string[] responses = await Task.WhenAll(
        client.SendRequestAsync(firstRequest),
        client.SendRequestAsync(secondRequest));
    Console.WriteLine("клиент 1: " + responses[0]);
    Console.WriteLine("клиент 2: " + responses[1]);
}
