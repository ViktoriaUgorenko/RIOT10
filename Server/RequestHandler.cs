using System.Text.Encodings.Web;
using System.Text.Json;
using Npgsql;

namespace ServerApp;

public class RequestHandler
{
    private static readonly JsonSerializerOptions ResponseJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly BusinessLogic _businessLogic;

    public RequestHandler(BusinessLogic businessLogic)
    {
        _businessLogic = businessLogic;
    }

    public string Handle(string requestJson, int clientId = 0)
    {
        try
        {
            RequestEnvelope? request = JsonSerializer.Deserialize<RequestEnvelope>(
                requestJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            if (request is null || string.IsNullOrWhiteSpace(request.Operation))
                return Error("некорректный запрос: не указана операция");

            return request.Operation switch
            {
                "CreateOrder" => HandleCreateOrder(request.Data, clientId),
                "PlaceOrder" => HandlePlaceOrder(request.Data, useTransaction: true, clientId: clientId),
                "PlaceOrderWithoutTransaction" =>
                    HandlePlaceOrder(request.Data, useTransaction: false, clientId: clientId),
                "CustomizeBouquet" => HandleCustomizeBouquet(request.Data, clientId),
                "GetFlorists" => HandleGetFlorists(clientId),
                "GetOrders" => HandleGetOrders(clientId),
                "AssignFlorist" => HandleAssignFlorist(request.Data, clientId),
                "ArrangeDelivery" => HandleArrangeDelivery(request.Data, clientId),
                "ReserveBouquet" => HandleReserveBouquet(request.Data, clientId),
                "GetStock" => HandleGetStock(clientId),
                "SetStock" => HandleSetStock(request.Data, clientId),
                "GetReplicationStatus" => HandleGetReplicationStatus(clientId),
                "SetInstanceAvailability" => HandleSetInstanceAvailability(request.Data, clientId),
                "GetPubSubStatus" => HandleGetPubSubStatus(),
                "GetPubSubLogs" => HandleGetPubSubLogs(request.Data),
                "SetPubSubAvailability" => HandleSetPubSubAvailability(request.Data),
                "RegisterSubscriber" => HandleRegisterSubscriber(request.Data),
                "RetryPendingEvents" => HandleRetryPendingEvents(request.Data),
                "GetConsensusStatus" => HandleGetConsensusStatus(),
                "GetConsensusLogs" => HandleGetConsensusLogs(request.Data),
                "ElectConsensusLeader" => HandleElectConsensusLeader(),
                "SetConsensusNodeAvailability" => HandleSetConsensusNodeAvailability(request.Data),
                "CheckConsensusHeartbeat" => HandleCheckConsensusHeartbeat(request.Data),
                "SetConsensusVote" => HandleSetConsensusVote(request.Data),
                "ProposeOrderStatus" => HandleProposeOrderStatus(request.Data),
                "SlowOperation" => HandleSlowOperation(),
                "GetServerTime" => HandleGetServerTime(),
                _ => Error($"неизвестная операция: {request.Operation}")
            };
        }
        catch (JsonException)
        {
            return Error("некорректные входные данные: JSON имеет неверный формат");
        }
        catch (BusinessException ex)
        {
            return Error(ex.Message);
        }
        catch (NpgsqlException ex)
        {
            return Error($"ошибка базы данных: {ex.Message}");
        }
        catch (Exception ex)
        {
            return Error($"внутренняя ошибка сервера: {ex.Message}");
        }
    }

    private string HandleCreateOrder(JsonElement data, int clientId)
    {
        string customerName = GetRequiredString(data, "customerName");
        string bouquetName = GetRequiredString(data, "bouquetName");
        string address = GetRequiredString(data, "deliveryAddress");
        string scheduledAt = GetRequiredString(data, "scheduledAt");

        var order = _businessLogic.CreateOrder(
            customerName, bouquetName, address, scheduledAt, clientId);

        return Success("OrderCreated", new
        {
            orderId = order.Id,
            customer = order.Customer.Name,
            bouquetId = order.Bouquet.Id,
            bouquet = order.Bouquet.Name,
            scheduledAt = order.ScheduledAt.ToString("yyyy-MM-ddTHH:mm:ss"),
            status = order.Status
        });
    }

    private string HandlePlaceOrder(JsonElement data, bool useTransaction, int clientId)
    {
        string customerName = GetRequiredString(data, "customerName");
        string bouquetName = GetRequiredString(data, "bouquetName");
        string address = GetRequiredString(data, "deliveryAddress");
        string scheduledAt = GetRequiredString(data, "scheduledAt");
        bool simulateFailure = GetOptionalBoolean(data, "simulateFailure");

        Order order = _businessLogic.PlaceOrder(
            customerName,
            bouquetName,
            address,
            scheduledAt,
            useTransaction,
            simulateFailure,
            clientId);

        return Success("OrderPlaced", new
        {
            orderId = order.Id,
            customer = order.Customer.Name,
            bouquetId = order.Bouquet.Id,
            bouquet = order.Bouquet.Name,
            scheduledAt = order.ScheduledAt.ToString("yyyy-MM-ddTHH:mm:ss"),
            status = order.Status,
            transaction = useTransaction ? "COMMIT" : "NONE",
            available = _businessLogic.GetAvailableBouquets(clientId, bouquetName)
        });
    }

    private string HandleCustomizeBouquet(JsonElement data, int clientId)
    {
        string bouquetId = GetRequiredString(data, "bouquetId");

        if (!data.TryGetProperty("flowers", out JsonElement flowersElement) ||
            flowersElement.ValueKind != JsonValueKind.Array)
        {
            throw new BusinessException("некорректные входные данные: поле должно быть массивом");
        }

        List<string> flowers = flowersElement
            .EnumerateArray()
            .Select(x => x.GetString())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Cast<string>()
            .ToList();

        var bouquet = _businessLogic.CustomizeBouquet(bouquetId, flowers, clientId);

        return Success("BouquetPrepared", new
        {
            bouquetId = bouquet.Id,
            bouquet = bouquet.Name,
            flowers = bouquet.Flowers
        });
    }

    private string HandleAssignFlorist(JsonElement data, int clientId)
    {
        string orderId = GetRequiredString(data, "orderId");
        string floristName = GetRequiredString(data, "floristName");

        var florist = _businessLogic.AssignFlorist(orderId, floristName, clientId);

        return Success("FloristAssigned", new
        {
            orderId,
            floristId = florist.Id,
            florist = florist.Name
        });
    }

    private string HandleGetFlorists(int clientId)
    {
        var florists = _businessLogic.GetFlorists(clientId)
            .Select(florist => new { floristId = florist.Id, florist = florist.Name });

        return Success("FloristsListed", new { florists });
    }

    private string HandleGetOrders(int clientId)
    {
        var orders = _businessLogic.GetOrders(clientId).Select(order => new
        {
            orderId = order.Id,
            customer = order.Customer.Name,
            bouquet = order.Bouquet.Name,
            flowers = order.Bouquet.Flowers,
            deliveryAddress = order.DeliveryAddress,
            scheduledAt = order.ScheduledAt.ToString("yyyy-MM-ddTHH:mm:ss"),
            floristId = order.FloristId,
            status = order.Status
        });

        return Success("OrdersListed", new { orders });
    }

    private string HandleArrangeDelivery(JsonElement data, int clientId)
    {
        string orderId = GetRequiredString(data, "orderId");

        var delivery = _businessLogic.ArrangeDelivery(orderId, clientId);

        return Success("DeliveryArranged", new
        {
            deliveryId = delivery.Id,
            orderId = delivery.OrderId,
            address = delivery.Address,
            status = delivery.Status
        });
    }

    private string HandleReserveBouquet(JsonElement data, int clientId)
    {
        string customerName = $"Клиент-{clientId}";
        string bouquetName = GetOptionalString(
            data, "bouquetName", BusinessLogic.SharedBouquetName);

        bool reserved = _businessLogic.ReserveBouquet(customerName, clientId, bouquetName);

        if (!reserved)
            return Error($"букет «{bouquetName}» закончился, мест больше нет");

        return Success("BouquetReserved", new
        {
            customer = customerName,
            bouquet = bouquetName,
            available = _businessLogic.GetAvailableBouquets(clientId, bouquetName)
        });
    }

    private string HandleGetStock(int clientId)
    {
        var inventory = _businessLogic.GetInventory(clientId)
            .Select(item => new
            {
                bouquetName = item.BouquetName,
                available = item.Available
            });
        return Success("StockListed", new
        {
            bouquet = BusinessLogic.SharedBouquetName,
            available = _businessLogic.GetAvailableBouquets(clientId),
            inventory
        });
    }

    private string HandleSetStock(JsonElement data, int clientId)
    {
        string bouquetName = GetOptionalString(
            data, "bouquetName", BusinessLogic.SharedBouquetName);
        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("available", out JsonElement value) ||
            value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out int available) ||
            available < 0)
        {
            throw new BusinessException(
                "некорректные входные данные: поле available должно быть целым неотрицательным числом");
        }

        _businessLogic.SetAvailableBouquets(available, clientId, bouquetName);
        return Success("StockUpdated", new
        {
            bouquet = bouquetName,
            available
        });
    }

    private string HandleGetReplicationStatus(int clientId)
    {
        ReplicationStatus status = _businessLogic.GetReplicationStatus(clientId);
        return Success("ReplicationStatus", new
        {
            primary = status.Primary,
            replica = status.Replica,
            activeInstance = status.ActiveInstance,
            synchronized = status.Synchronized,
            primaryInventory = status.PrimaryInventory?.Select(item => new
            {
                bouquetName = item.BouquetName,
                available = item.Available
            }),
            replicaInventory = status.ReplicaInventory?.Select(item => new
            {
                bouquetName = item.BouquetName,
                available = item.Available
            })
        });
    }

    private string HandleSetInstanceAvailability(JsonElement data, int clientId)
    {
        string instance = GetRequiredString(data, "instance");
        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("available", out JsonElement value) ||
            value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new BusinessException(
                "некорректные входные данные: поле available должно быть логическим");
        }

        ReplicationStatus status = _businessLogic.SetInstanceAvailability(
            instance, value.GetBoolean(), clientId);
        return Success("InstanceAvailabilityChanged", new
        {
            primary = status.Primary,
            replica = status.Replica,
            synchronized = status.Synchronized
        });
    }

    // возвращает агрегированные счётчики Broker и Subscriber для клиентского меню
    private string HandleGetPubSubStatus()
    {
        var brokers = _businessLogic.PubSub.GetBrokerStatuses().Select(broker => new
        {
            name = broker.Name,
            available = broker.Available,
            pendingEvents = broker.PendingEvents
        });
        var subscribers = _businessLogic.PubSub.GetSubscriberStatuses().Select(subscriber => new
        {
            name = subscriber.Name,
            available = subscriber.Available,
            receivedEvents = subscriber.ReceivedEvents,
            eventCounts = subscriber.EventCounts,
            eventTypes = subscriber.EventTypes
        });

        return Success("PubSubStatus", new { brokers, subscribers });
    }

    // отдаёт журнал Pub/Sub по умолчанию скрывает только стартовые записи регистрации подписок
    private string HandleGetPubSubLogs(JsonElement data)
    {
        int limit = 30;
        bool includeSubscriptions = false;
        bool includeAll = false;

        if (data.ValueKind == JsonValueKind.Object)
        {
            if (data.TryGetProperty("limit", out JsonElement limitElement) &&
                limitElement.ValueKind == JsonValueKind.Number &&
                limitElement.TryGetInt32(out int requestedLimit))
            {
                limit = Math.Clamp(requestedLimit, 1, 200);
            }

            if (data.TryGetProperty("includeSubscriptions", out JsonElement subscriptionsElement) &&
                subscriptionsElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                includeSubscriptions = subscriptionsElement.GetBoolean();
            }

            if (data.TryGetProperty("includeAll", out JsonElement includeAllElement) &&
                includeAllElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                includeAll = includeAllElement.GetBoolean();
            }
        }

        IReadOnlyList<PubSubLogEntry> allLogs = _businessLogic.PubSub.Logs;
        PubSubLogEntry[] visibleLogs = allLogs
            .Where(entry => includeSubscriptions ||
                !string.Equals(entry.Result, "SUBSCRIBED", StringComparison.Ordinal))
            .ToArray();
        PubSubLogEntry[] filteredLogs = includeAll
            ? visibleLogs
            : visibleLogs.TakeLast(limit).ToArray();

        var logs = filteredLogs.Select(entry => new
        {
            timestamp = entry.Timestamp.ToString("HH:mm:ss.fff"),
            entry.ClientId,
            entry.EventId,
            entry.EventType,
            entry.Component,
            entry.Result,
            entry.Details
        });

        return Success("PubSubLogs", new
        {
            logs,
            total = visibleLogs.Length,
            returned = filteredLogs.Length
        });
    }

    // позволяет демонстрационно отключить/восстановить Broker или Subscriber без остановки сервера
    private string HandleSetPubSubAvailability(JsonElement data)
    {
        string component = GetRequiredString(data, "component");
        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("available", out JsonElement value) ||
            value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new BusinessException(
                "некорректные входные данные: поле available должно быть логическим");
        }

        _businessLogic.PubSub.SetAvailability(component, value.GetBoolean());
        return Success("PubSubAvailabilityChanged", new
        {
            component,
            available = value.GetBoolean()
        });
    }

    // проверяет типы событий из запроса и регистрирует нового получателя на обоих Broker
    private string HandleRegisterSubscriber(JsonElement data)
    {
        string name = GetRequiredString(data, "name");
        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("eventTypes", out JsonElement eventTypesElement) ||
            eventTypesElement.ValueKind != JsonValueKind.Array)
        {
            throw new BusinessException(
                "некорректные входные данные: поле eventTypes должно быть массивом");
        }

        string[] eventTypes = eventTypesElement.EnumerateArray()
            .Select(value => value.ValueKind == JsonValueKind.String ? value.GetString() : null)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Cast<string>()
            .ToArray();
        if (eventTypes.Length == 0 ||
            eventTypes.Length != eventTypesElement.GetArrayLength())
        {
            throw new BusinessException(
                "некорректные входные данные: eventTypes должен содержать строки типов событий");
        }

        try
        {
            EventSubscriber subscriber = _businessLogic.PubSub.AddSubscriber(name, eventTypes);
            return Success("SubscriberRegistered", new
            {
                name = subscriber.Name,
                eventTypes
            });
        }
        catch (ArgumentException ex)
        {
            throw new BusinessException($"некорректная подписка: {ex.Message}");
        }
        catch (InvalidOperationException ex)
        {
            throw new BusinessException(ex.Message);
        }
    }

    // запускает повторную обработку незавершённых доставок; имя Broker можно указать явно
    private string HandleRetryPendingEvents(JsonElement data)
    {
        string? brokerName = GetOptionalString(data, "broker", "");
        int remaining = _businessLogic.PubSub.RetryPendingAsync(
            string.IsNullOrWhiteSpace(brokerName) ? null : brokerName)
            .GetAwaiter()
            .GetResult();
        return Success("PendingEventsRetried", new { remaining });
    }

    private string HandleGetConsensusStatus()
    {
        ConsensusStatus status = _businessLogic.PubSub.Consensus.GetStatus();
        var nodes = status.Nodes.Select(node => new
        {
            id = node.Id,
            state = node.State.ToString().ToUpperInvariant(),
            role = node.Role.ToString().ToUpperInvariant(),
            peerIds = node.PeerIds
        });

        return Success("ConsensusStatus", new
        {
            nodes,
            leaderId = status.LeaderId,
            availableNodes = status.AvailableNodes,
            majority = status.Majority
        });
    }

    private string HandleGetConsensusLogs(JsonElement data)
    {
        int limit = 50;
        bool includeAll = data.ValueKind == JsonValueKind.Object &&
            data.TryGetProperty("includeAll", out JsonElement includeAllElement) &&
            includeAllElement.ValueKind == JsonValueKind.True;
        if (data.ValueKind == JsonValueKind.Object &&
            data.TryGetProperty("limit", out JsonElement limitElement) &&
            limitElement.ValueKind == JsonValueKind.Number &&
            limitElement.TryGetInt32(out int requestedLimit))
        {
            limit = Math.Clamp(requestedLimit, 1, 500);
        }

        IReadOnlyList<ConsensusLogEntry> allLogs = _businessLogic.PubSub.Consensus.Logs;
        ConsensusLogEntry[] selectedLogs = includeAll
            ? allLogs.ToArray()
            : allLogs.TakeLast(limit).ToArray();
        var logs = selectedLogs.Select(entry => new
        {
            timestamp = entry.Timestamp.ToString("HH:mm:ss.fff"),
            nodeId = entry.NodeId,
            action = entry.Action,
            details = entry.Details
        });
        return Success("ConsensusLogs", new
        {
            logs,
            total = allLogs.Count,
            returned = selectedLogs.Length
        });
    }

    private string HandleElectConsensusLeader()
    {
        ConsensusElectionResult result = _businessLogic.PubSub.Consensus.ElectLeader();
        return Success("ConsensusElection", new
        {
            elected = result.Elected,
            leaderId = result.LeaderId,
            error = result.Error
        });
    }

    private string HandleSetConsensusNodeAvailability(JsonElement data)
    {
        int nodeId = GetRequiredInt(data, "nodeId");
        bool available = GetRequiredBoolean(data, "available");
        _businessLogic.PubSub.Consensus.SetNodeAvailability(nodeId, available);
        ConsensusStatus status = _businessLogic.PubSub.Consensus.GetStatus();
        return Success("ConsensusNodeAvailabilityChanged", new
        {
            nodeId,
            available,
            leaderId = status.LeaderId,
            availableNodes = status.AvailableNodes,
            majority = status.Majority
        });
    }

    private string HandleCheckConsensusHeartbeat(JsonElement data)
    {
        int sourceNodeId = GetRequiredInt(data, "sourceNodeId");
        int targetNodeId = GetRequiredInt(data, "targetNodeId");
        bool alive = _businessLogic.PubSub.Consensus.CheckHeartbeat(sourceNodeId, targetNodeId);
        return Success("ConsensusHeartbeat", new { sourceNodeId, targetNodeId, alive });
    }

    private string HandleSetConsensusVote(JsonElement data)
    {
        int nodeId = GetRequiredInt(data, "nodeId");
        bool voteYes = GetRequiredBoolean(data, "voteYes");
        _businessLogic.PubSub.Consensus.SetVote(nodeId, voteYes);
        return Success("ConsensusVoteConfigured", new
        {
            nodeId,
            vote = voteYes ? "YES" : "NO"
        });
    }

    private string HandleProposeOrderStatus(JsonElement data)
    {
        string orderStatus = GetRequiredString(data, "orderStatus");
        ConsensusProposalResult result = _businessLogic.PubSub.Consensus.Propose(
            $"OrderStatus={orderStatus}");
        return Success("OrderStatusProposal", new
        {
            value = result.Value,
            leaderId = result.LeaderId,
            yesVotes = result.YesVotes,
            noVotes = result.NoVotes,
            majority = result.Majority,
            consensusAchieved = result.ConsensusAchieved
        });
    }

    private string HandleSlowOperation()
    {
        Thread.Sleep(10_000);

        return Success("SlowOperationCompleted", new
        {
            processedAt = DateTime.Now.ToString("HH:mm:ss.fff"),
            delaySeconds = 10
        });
    }
    
    private string HandleGetServerTime()
    {
        return Success("ServerTime", new
        {
            serverTime = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fff"),
            serverTimeTicks = DateTime.UtcNow.Ticks
        });
    }

    public static string ExtractOperationName(string requestJson)
    {
        try
        {
            using var json = JsonDocument.Parse(requestJson);
            return json.RootElement.TryGetProperty("operation", out var op)
                ? op.GetString() ?? "?"
                : "?";
        }
        catch
        {
            return "INVALID";
        }
    }

    private static string GetRequiredString(JsonElement data, string propertyName)
    {
        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new BusinessException(
                $"некорректные входные данные: поле {propertyName} обязательно");
        }

        return value.GetString()!.Trim();
    }

    private static int GetRequiredInt(JsonElement data, string propertyName)
    {
        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out int number))
        {
            throw new BusinessException(
                $"некорректные входные данные: поле {propertyName} должно быть целым числом");
        }

        return number;
    }

    private static bool GetRequiredBoolean(JsonElement data, string propertyName)
    {
        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new BusinessException(
                $"некорректные входные данные: поле {propertyName} должно быть логическим");
        }

        return value.GetBoolean();
    }

    private static string GetOptionalString(
        JsonElement data, string propertyName, string defaultValue)
    {
        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty(propertyName, out JsonElement value))
        {
            return defaultValue;
        }

        if (value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new BusinessException(
                $"некорректные входные данные: поле {propertyName} должно быть непустой строкой");
        }

        return value.GetString()!.Trim();
    }

    private static bool GetOptionalBoolean(JsonElement data, string propertyName)
    {
        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty(propertyName, out JsonElement value))
        {
            return false;
        }

        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new BusinessException(
                $"некорректные входные данные: поле {propertyName} должно быть логическим");

        return value.GetBoolean();
    }

    private string Success(string eventName, object data) =>
        JsonSerializer.Serialize(new
        {
            success = true,
            @event = eventName,
            data,
            instance = _businessLogic.ActiveInstance
        }, ResponseJsonOptions);

    private static string Error(string message) =>
        JsonSerializer.Serialize(new { success = false, error = message }, ResponseJsonOptions);
}

public class RequestEnvelope
{
    public string Operation { get; set; } = "";
    public JsonElement Data { get; set; }
}
