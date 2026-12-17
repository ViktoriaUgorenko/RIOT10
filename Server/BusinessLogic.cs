using System.Threading;
using Npgsql;

namespace ServerApp;

public sealed class BusinessLogic : IDisposable
{
    private readonly FlowerDeliveryDatabase _primaryDatabase;
    private readonly FlowerDeliveryDatabase _replicaDatabase;
    private readonly object _stateLock = new();
    private readonly object _logLock = new();
    private readonly AsyncLocal<string?> _activeInstance = new();
    private readonly List<ReservationLogEntry> _reservationLogEntries = new();
    private bool _primaryAvailable = true;
    private bool _replicaAvailable = true;

    public const string SharedBouquetName = "Ромашки";

    public event EventHandler<ReservationLogEventArgs>? ReservationLog;

    public PubSubSystem PubSub { get; }

    public string? ActiveInstance => _activeInstance.Value;

    public IReadOnlyList<ReservationLogEntry> ReservationLogEntries
    {
        get
        {
            lock (_logLock)
            {
                return _reservationLogEntries.ToList();
            }
        }
    }

    public BusinessLogic(
        string? connectionString = null,
        string? schema = null,
        bool deleteSchemaOnDispose = true,
        string? replicaSchema = null)
    {
        _primaryDatabase = new FlowerDeliveryDatabase(
            connectionString, schema, deleteSchemaOnDispose);

        FlowerDeliveryDatabase? replicaDatabase = null;
        try
        {
        
            replicaDatabase = new FlowerDeliveryDatabase(
                connectionString,
                replicaSchema ?? $"{_primaryDatabase.SchemaName}_replica",
                deleteSchemaOnDispose);
            replicaDatabase.SynchronizeFrom(_primaryDatabase);
            _replicaDatabase = replicaDatabase;
            PubSub = new PubSubSystem(
                entry => LogReservation(entry.ClientId, entry.ToString()),
                retryDelay: TimeSpan.FromSeconds(2));
        }
        catch
        {
            try
            {
                replicaDatabase?.Dispose();
            }
            finally
            {
                _primaryDatabase.Dispose();
            }

            throw;
        }
    }

    public int GetAvailableBouquets(
        int clientId = 0, string bouquetName = SharedBouquetName) =>
        ExecuteRead("GetStock", database => database.GetAvailableBouquets(bouquetName), clientId);

    public IReadOnlyCollection<InventoryItem> GetInventory(int clientId = 0) =>
        ExecuteRead("GetStock", database => database.GetInventory(), clientId);

    public void SetAvailableBouquets(
        int count, int clientId = 0, string bouquetName = SharedBouquetName)
    {
        ExecuteWrite(
            "SetStock",
            database =>
            {
                database.SetAvailableBouquets(count, bouquetName);
                return true;
            },
            clientId,
            retryOnReplicaAfterPrimaryFailure: true);
    }

    public bool ReserveBouquet(
        string customerName, int clientId = 0, string bouquetName = SharedBouquetName)
    {
        ValidateText(customerName, "customerName");
        ValidateText(bouquetName, "bouquetName");
        bool reserved = ExecuteWrite(
            "ReserveBouquet",
            database =>
            {
                int available = database.GetAvailableBouquets(bouquetName);
                LogReservation(clientId, $"Available = {available}");
                if (available <= 0)
                    return false;

                Thread.Sleep(3000);
                return database.TryReserveBouquet(bouquetName);
            },
            clientId);
        if (reserved)
        {
            // публикуем факт резервирования только после успешного изменения остатка в бд
            PublishEvent(
                FlowerDeliveryEventTypes.BouquetReserved,
                bouquetName,
                clientId,
                new Dictionary<string, string?> { ["customerName"] = customerName });
        }

        return reserved;
    }

    public Order CreateOrder(
        string customerName,
        string bouquetName,
        string deliveryAddress,
        string scheduledAt,
        int clientId = 0)
    {
        ValidateOrderText(customerName, bouquetName, deliveryAddress, scheduledAt);
        DateTime scheduledTime = ParseScheduledAt(scheduledAt);
        Order order = ExecuteWrite(
            "CreateOrder",
            database => database.CreateOrder(
                customerName, bouquetName, deliveryAddress, scheduledTime),
            clientId);
        // событие создаётся после успешного сохранения заказа, а не до операции с бд
        PublishOrderCreated(order, clientId);
        return order;
    }

    public Order PlaceOrder(
        string customerName,
        string bouquetName,
        string deliveryAddress,
        string scheduledAt,
        bool useTransaction,
        bool simulateFailure,
        int clientId = 0)
    {
        ValidateOrderText(customerName, bouquetName, deliveryAddress, scheduledAt);

        DateTime scheduledTime = ParseScheduledAt(scheduledAt);
        Order order = ExecuteWrite(
            $"PlaceOrder (transaction = {useTransaction})",
            database => database.PlaceOrder(
                customerName,
                bouquetName,
                deliveryAddress,
                scheduledTime,
                useTransaction,
                simulateFailure,
                message => LogReservation(clientId, message)),
            clientId);
        // при любом варианте транзакции событие публикуется только после успешного возврата заказа
        PublishOrderCreated(order, clientId);
        return order;
    }

    public Bouquet CustomizeBouquet(
        string bouquetId, List<string> flowers, int clientId = 0)
    {
        if (flowers is null || flowers.Count == 0 || flowers.Any(string.IsNullOrWhiteSpace))
        {
            throw new BusinessException(
                "некорректные входные данные: список цветов не должен быть пустым");
        }

        Bouquet bouquet = ExecuteWrite(
            "CustomizeBouquet",
            database => database.CustomizeBouquet(
                bouquetId, flowers.Select(x => x.Trim()).ToList()),
            clientId,
            retryOnReplicaAfterPrimaryFailure: true);
        // событие содержит результат подготовки букета и его состав
        PublishEvent(
            FlowerDeliveryEventTypes.BouquetPrepared,
            bouquet.Id,
            clientId,
            new Dictionary<string, string?>
            {
                ["bouquetName"] = bouquet.Name,
                ["flowers"] = string.Join(", ", bouquet.Flowers)
            });
        return bouquet;
    }

    public Florist AssignFlorist(string orderId, string floristName, int clientId = 0)
    {
        ValidateText(floristName, "floristName");
        Florist florist = ExecuteWrite(
            "AssignFlorist",
            database => database.AssignFlorist(orderId, floristName),
            clientId,
            retryOnReplicaAfterPrimaryFailure: true);
        // назначение флориста становится событием для заинтересованных сервисов
        PublishEvent(
            FlowerDeliveryEventTypes.FloristAssigned,
            orderId,
            clientId,
            new Dictionary<string, string?>
            {
                ["floristId"] = florist.Id,
                ["floristName"] = florist.Name
            });
        return florist;
    }

    public IReadOnlyCollection<Florist> GetFlorists(int clientId = 0) =>
        ExecuteRead("GetFlorists", database => database.GetFlorists(), clientId);

    public Delivery ArrangeDelivery(string orderId, int clientId = 0)
    {
        Delivery delivery = ExecuteWrite(
            "ArrangeDelivery",
            database => database.ArrangeDelivery(orderId),
            clientId);
        // передаём подписчикам факт организации доставки и данные 
        PublishEvent(
            FlowerDeliveryEventTypes.DeliveryArranged,
            delivery.Id,
            clientId,
            new Dictionary<string, string?>
            {
                ["orderId"] = delivery.OrderId,
                ["address"] = delivery.Address
            });
        return delivery;
    }

    public IReadOnlyCollection<Order> GetOrders(int clientId = 0) =>
        ExecuteRead("GetOrders", database => database.GetOrders(), clientId);

    // пеобразует сохранённый заказ в событие и передаёт его Publisher-у для публикации подписчикам
    private void PublishOrderCreated(Order order, int clientId) =>
        PublishEvent(
            FlowerDeliveryEventTypes.OrderCreated,
            order.Id,
            clientId,
            new Dictionary<string, string?>
            {
                ["customerName"] = order.Customer.Name,
                ["bouquetName"] = order.Bouquet.Name,
                ["deliveryAddress"] = order.DeliveryAddress,
                ["scheduledAt"] = order.ScheduledAt.ToString("O")
            });

    // создаёт событие Pub/Sub и передаёт его Publisher-у для публикации подписчикам
    private void PublishEvent(
        string eventType,
        string entityId,
        int clientId,
        IReadOnlyDictionary<string, string?> data)
    {
        // этот метод вызывается после успешной записи изменения в бд
        var @event = new PubSubEvent(eventType, entityId, clientId, data);
        // ожидаем результат Publisher-а чтобы вернуть ошибку если ни один Broker не принял событие
        PublishResult result = PubSub.Publisher
            .PublishAsync(@event)
            .GetAwaiter()
            .GetResult();
        if (!result.Success)
            throw new BusinessException(
                result.Error ?? "событие не было опубликовано");
    }

    public ReplicationStatus GetReplicationStatus(int clientId = 0)
    {
        lock (_stateLock)
        {
            RefreshAvailability(ref _primaryAvailable, _primaryDatabase, "Primary", clientId);
            RefreshAvailability(ref _replicaAvailable, _replicaDatabase, "Replica", clientId);

            IReadOnlyCollection<InventoryItem>? primaryInventory = _primaryAvailable
                ? _primaryDatabase.GetInventory()
                : null;
            IReadOnlyCollection<InventoryItem>? replicaInventory = _replicaAvailable
                ? _replicaDatabase.GetInventory()
                : null;
            bool? synchronized = _primaryAvailable && _replicaAvailable
                ? _primaryDatabase.GetStateFingerprint() ==
                  _replicaDatabase.GetStateFingerprint()
                : null;

            return new ReplicationStatus(
                _primaryAvailable ? "AVAILABLE" : "UNAVAILABLE",
                _replicaAvailable ? "AVAILABLE" : "UNAVAILABLE",
                _primaryAvailable ? "Primary" : _replicaAvailable ? "Replica" : "NONE",
                synchronized,
                primaryInventory,
                replicaInventory);
        }
    }


    public ReplicationStatus SetInstanceAvailability( 
        string instance, bool available, int clientId = 0)
    {
        lock (_stateLock)
        {
            if (string.Equals(instance, "Primary", StringComparison.OrdinalIgnoreCase))
            {
                if (available)
                {
                    _primaryDatabase.CheckAvailability();

                    _primaryAvailable = true;
                    LogReservation(clientId, "Primary → RECOVERY / AVAILABLE");

                    if (_replicaAvailable)
                        return SynchronizePrimaryFromReplica(clientId);

                    LogReservation(
                        clientId,
                        "Recovery synchronization → DEFERRED (Replica UNAVAILABLE)");
                }
                else
                {
                    _primaryAvailable = false;
                    LogReservation(clientId, "Primary → UNAVAILABLE");
                }
            }
            else if (string.Equals(instance, "Replica", StringComparison.OrdinalIgnoreCase))
            {
                if (available)
                {
                    _replicaDatabase.CheckAvailability();

                    _replicaAvailable = true;
                    LogReservation(clientId, "Replica → AVAILABLE");

                    if (_primaryAvailable)
                        return SynchronizeReplicaFromPrimary(clientId);
                }
                else
                {
                    _replicaAvailable = false;
                    LogReservation(clientId, "Replica → UNAVAILABLE");
                }
            }
            else
            {
                throw new BusinessException(
                    "некорректные входные данные: instance должен быть Primary или Replica");
            }

            return GetReplicationStatus(clientId);
        }
    }

    private ReplicationStatus SynchronizePrimaryFromReplica(int clientId)
    {
        lock (_stateLock)
        {
            if (!_primaryAvailable || !_replicaAvailable)
            {
                throw new BusinessException(
                    "синхронизация невозможна: Primary и Replica должны быть доступны");
            }

            LogReservation(clientId, "Recovery synchronization → START (Replica → Primary)");
            try
            {
                _primaryDatabase.SynchronizeFrom(_replicaDatabase);
            }
            catch (NpgsqlException ex)
            {
                _primaryAvailable = false;
                LogReservation(clientId, $"Primary → UNAVAILABLE ({ex.Message})");
                throw new BusinessException($"ошибка синхронизации: {ex.Message}");
            }

            _activeInstance.Value = "Primary";
            LogReservation(clientId, "Recovery synchronization → SUCCESS");
            return GetReplicationStatus(clientId);
        }
    }

    private ReplicationStatus SynchronizeReplicaFromPrimary(int clientId)
    {
        lock (_stateLock)
        {
            if (!_primaryAvailable || !_replicaAvailable)
            {
                throw new BusinessException(
                    "синхронизация невозможна: Primary и Replica должны быть доступны");
            }

            LogReservation(clientId, "Recovery synchronization → START (Primary → Replica)");
            try
            {
                _replicaDatabase.SynchronizeFrom(_primaryDatabase);
            }
            catch (NpgsqlException ex)
            {
                _replicaAvailable = false;
                LogReservation(clientId, $"Replica → UNAVAILABLE ({ex.Message})");
                throw new BusinessException($"ошибка синхронизации: {ex.Message}");
            }

            _activeInstance.Value = "Replica";
            LogReservation(clientId, "Recovery synchronization → SUCCESS");
            return GetReplicationStatus(clientId);
        }
    }

    public void Dispose()
    {
        try
        {
            _replicaDatabase.Dispose();
        }
        finally
        {
            _primaryDatabase.Dispose();
        }
    }

    private T ExecuteRead<T>(
        string operation, Func<FlowerDeliveryDatabase, T> action, int clientId)
    {
        lock (_stateLock)
        {
            LogReservation(clientId, $"{operation} → Primary CHECK");
            if (_primaryAvailable)
            {
                try
                {
                    T result = action(_primaryDatabase);
                    _activeInstance.Value = "Primary";
                    LogReservation(clientId, $"{operation} → Primary SUCCESS");
                    return result;
                }
                catch (NpgsqlException ex)
                {
                    _primaryAvailable = false;
                    LogReservation(clientId, $"Primary → UNAVAILABLE ({ex.Message})");
                }
            }

            if (!_replicaAvailable)
            {
                _activeInstance.Value = "NONE";
                throw new BusinessException(
                    "Primary и Replica недоступны; запрос не выполнен");
            }

            LogReservation(clientId, "Failover → START");
            try
            {
                T result = action(_replicaDatabase);
                _activeInstance.Value = "Replica";
                LogReservation(clientId, $"{operation} → SUCCESS Replica");
                return result;
            }
            catch (NpgsqlException ex)
            {
                _replicaAvailable = false;
                _activeInstance.Value = "NONE";
                LogReservation(clientId, $"Replica → UNAVAILABLE ({ex.Message})");
                throw new BusinessException(
                    $"Primary и Replica недоступны; ошибка Replica: {ex.Message}");
            }
        }
    }

    private T ExecuteWrite<T>( 
        string operation,
        Func<FlowerDeliveryDatabase, T> action,
        int clientId,
        bool retryOnReplicaAfterPrimaryFailure = false)
    {
        lock (_stateLock)
        {
            LogReservation(clientId, $"{operation} → Primary CHECK");
            if (_primaryAvailable)
            {
                try
                {
                    _primaryDatabase.CheckAvailability();
                }
                catch (NpgsqlException ex)
                {
                    _primaryAvailable = false;
                    LogReservation(clientId, $"Primary → UNAVAILABLE ({ex.Message})");
                }
            }
            else
            {
                LogReservation(clientId, "Primary → UNAVAILABLE");
            }

            LogReservation(clientId, $"{operation} → Replica CHECK");
            if (_replicaAvailable)
            {
                try
                {
                    _replicaDatabase.CheckAvailability();
                    LogReservation(clientId, "Replica → AVAILABLE");
                }
                catch (NpgsqlException ex)
                {
                    _replicaAvailable = false;
                    LogReservation(clientId, $"Replica → UNAVAILABLE ({ex.Message})");
                }
            }
            else
            {
                LogReservation(clientId, "Replica → UNAVAILABLE");
            }

            bool usePrimary = _primaryAvailable;
            FlowerDeliveryDatabase database;

            if (usePrimary)
            {
                LogReservation(clientId, $"{operation} → Primary UPDATE");
                database = _primaryDatabase;
            }
            else if (_replicaAvailable)
            {
                LogReservation(clientId, "Failover → START");
                LogReservation(clientId, $"{operation} → Replica UPDATE");
                database = _replicaDatabase;
            }
            else
            {
                _activeInstance.Value = "NONE";
                throw new BusinessException(
                    "Primary и Replica недоступны; изменение не выполнено");
            }

            T result;
            try
            {
                result = action(database);
            }
            catch (NpgsqlException ex)
            {
                if (usePrimary)
                {
                    _primaryAvailable = false;
                    _activeInstance.Value = "NONE";
                    LogReservation(clientId, $"Primary → UNAVAILABLE ({ex.Message})");

                    if (retryOnReplicaAfterPrimaryFailure && _replicaAvailable)
                    {
                        LogReservation(clientId, "Failover → START");
                        try
                        {
                            _replicaDatabase.CheckAvailability();
                            LogReservation(clientId, "Replica → AVAILABLE");
                            result = action(_replicaDatabase);
                            _activeInstance.Value = "Replica";
                            LogReservation(clientId, $"{operation} → SUCCESS Replica");
                            return result;
                        }
                        catch (NpgsqlException replicaError)
                        {
                            _replicaAvailable = false;
                            _activeInstance.Value = "NONE";
                            LogReservation(
                                clientId, $"Replica → UNAVAILABLE ({replicaError.Message})");
                            throw new BusinessException(
                                $"ошибка изменения данных в Primary и Replica: {replicaError.Message}");
                        }
                    }
                }
                else
                {
                    _replicaAvailable = false;
                    LogReservation(clientId, $"Replica → UNAVAILABLE ({ex.Message})");
                }

                _activeInstance.Value = "NONE";
                throw new BusinessException(
                    $"ошибка изменения данных в {(usePrimary ? "Primary" : "Replica")}: {ex.Message}");
            }
            catch
            {
                if (usePrimary)
                    ReplicatePrimaryToReplica(clientId);

                throw;
            }

            _activeInstance.Value = usePrimary ? "Primary" : "Replica";
            LogReservation(clientId, $"{operation} → SUCCESS via {_activeInstance.Value}");

            if (usePrimary)
                ReplicatePrimaryToReplica(clientId);

            return result;
        }
    }

    private void ReplicatePrimaryToReplica(int clientId)
    {
        if (!_replicaAvailable)
        {
            LogReservation(clientId, "Replication → DEFERRED (Replica UNAVAILABLE)");
            return;
        }

        LogReservation(clientId, "Replication → START (Primary → Replica)");
        try
        {
            _replicaDatabase.SynchronizeFrom(_primaryDatabase);
            LogReservation(clientId, "Replication → SUCCESS");
        }
        catch (NpgsqlException ex)
        {
            _replicaAvailable = false;
            LogReservation(clientId, $"Replication → FAIL ({ex.Message})");
        }
    }

    private void RefreshAvailability(
        ref bool available,
        FlowerDeliveryDatabase database,
        string instance,
        int clientId)
    {
        if (!available)
            return;

        try
        {
            database.CheckAvailability();
        }
        catch (NpgsqlException ex)
        {
            available = false;
            LogReservation(clientId, $"{instance} → UNAVAILABLE ({ex.Message})");
        }
    }

    public void ClearReservationLog()
    {
        lock (_logLock)
        {
            _reservationLogEntries.Clear();
        }
    }

    private void LogReservation(int clientId, string message)
    {
        var entry = new ReservationLogEntry
        {
            ClientId = clientId,
            Message = message,
            Timestamp = DateTime.Now
        };

        lock (_logLock)
        {
            _reservationLogEntries.Add(entry);
        }

        ReservationLog?.Invoke(this, new ReservationLogEventArgs
        {
            ClientId = clientId,
            Message = message,
            Timestamp = entry.Timestamp
        });
    }

    private static void ValidateOrderText(
        string customerName, string bouquetName, string deliveryAddress, string scheduledAt)
    {
        ValidateText(customerName, "customerName");
        ValidateText(bouquetName, "bouquetName");
        ValidateText(deliveryAddress, "deliveryAddress");
        ValidateText(scheduledAt, "scheduledAt");
    }

    private static DateTime ParseScheduledAt(string scheduledAt)
    {
        if (!DateTime.TryParse(scheduledAt, out DateTime scheduledTime))
        {
            throw new BusinessException(
                "некорректные входные данные: поле должно содержать дату и время");
        }

        return scheduledTime;
    }

    private static void ValidateText(string value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new BusinessException(
                $"некорректные входные данные: поле {field} обязательно");
        }
    }
}

public sealed record ReplicationStatus(
    string Primary,
    string Replica,
    string ActiveInstance,
    bool? Synchronized,
    IReadOnlyCollection<InventoryItem>? PrimaryInventory,
    IReadOnlyCollection<InventoryItem>? ReplicaInventory);

public class Customer
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

public class Bouquet
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Flowers { get; set; } = new();
}

public class InventoryItem
{
    public string BouquetName { get; set; } = "";
    public int Available { get; set; }
}

public class Order
{
    public string Id { get; set; } = "";
    public Customer Customer { get; set; } = new();
    public Bouquet Bouquet { get; set; } = new();
    public string DeliveryAddress { get; set; } = "";
    public DateTime ScheduledAt { get; set; }
    public string? FloristId { get; set; }
    public string Status { get; set; } = "";
}

public class Florist
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

public class Delivery
{
    public string Id { get; set; } = "";
    public string OrderId { get; set; } = "";
    public string Address { get; set; } = "";
    public string Status { get; set; } = "";
}

public class BusinessException : Exception
{
    public BusinessException(string message) : base(message) { }
}

public class ReservationLogEventArgs : EventArgs
{
    public int ClientId { get; set; }
    public string Message { get; set; } = "";
    public DateTime Timestamp { get; set; }
}

public class ReservationLogEntry
{
    public int ClientId { get; set; }
    public string Message { get; set; } = "";
    public DateTime Timestamp { get; set; }

    public override string ToString() =>
        $"[{Timestamp:HH:mm:ss.fff}] Client {ClientId} → {Message}";
}
