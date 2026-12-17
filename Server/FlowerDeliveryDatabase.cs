using System.Data;
using System.Globalization;
using System.Text.Json;
using Npgsql;

namespace ServerApp;

public sealed class FlowerDeliveryDatabase : IDisposable
{
    private readonly NpgsqlConnection _connection;
    private readonly string _schema;
    private readonly bool _deleteSchemaOnDispose;
    private readonly object _gate = new();

    public string SchemaName => _schema;

    public FlowerDeliveryDatabase(
        string? connectionString = null,
        string? schema = null,
        bool deleteSchemaOnDispose = true)
    {
        connectionString ??= Environment.GetEnvironmentVariable(
            "FLOWER_DELIVERY_CONNECTION_STRING");
        
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "задайте строку подключения PostgreSQL в переменной " +
                "FLOWER_DELIVERY_CONNECTION_STRING");
        }

        _schema = schema ?? $"flower_test_{Guid.NewGuid():N}";
        if (!_schema.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ||
            _schema.Length == 0 || char.IsDigit(_schema[0]))
        {
            throw new ArgumentException("Недопустимое имя схемы PostgreSQL.", nameof(schema));
        }

        _deleteSchemaOnDispose = deleteSchemaOnDispose;
        _connection = new NpgsqlConnection(connectionString);
        try
        {
            _connection.Open();
            using (var createSchema = _connection.CreateCommand())
            {
                createSchema.CommandText = $"CREATE SCHEMA IF NOT EXISTS \"{_schema}\";";
                createSchema.ExecuteNonQuery();
            }

            using (var setSchema = _connection.CreateCommand())
            {
                setSchema.CommandText = $"SET search_path TO \"{_schema}\";";
                setSchema.ExecuteNonQuery();
            }
            InitializeSchema();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    public int GetAvailableBouquets(string bouquetName = BusinessLogic.SharedBouquetName)
    {
        lock (_gate)
        {
            using var command = CreateCommand(
                "SELECT Available FROM Inventory WHERE BouquetName = @name;");
            command.Parameters.AddWithValue("name", bouquetName);
            object? available = command.ExecuteScalar();
            return available is null
                ? 0
                : Convert.ToInt32(available, CultureInfo.InvariantCulture);
        }
    }

    public IReadOnlyCollection<InventoryItem> GetInventory()
    {
        lock (_gate)
        {
            var inventory = new List<InventoryItem>();
            using var command = CreateCommand(
                "SELECT BouquetName, Available FROM Inventory ORDER BY BouquetName;");
            using NpgsqlDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                inventory.Add(new InventoryItem
                {
                    BouquetName = reader.GetString(0),
                    Available = reader.GetInt32(1)
                });
            }

            return inventory;
        }
    }

    public void CheckAvailability()
    {
        lock (_gate)
        {
            EnsureConnected();
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT 1;";
            command.ExecuteScalar();
        }
    }

    public void SynchronizeFrom(FlowerDeliveryDatabase source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (ReferenceEquals(this, source))
            return;

        lock (_gate)
        {
            EnsureConnected();
            using var transaction = _connection.BeginTransaction();
            try
            {
                using (var truncate = CreateCommand(
                           $"TRUNCATE TABLE \"{_schema}\".deliveries, " +
                           $"\"{_schema}\".bouquets, \"{_schema}\".orders, " +
                           $"\"{_schema}\".inventory, \"{_schema}\".florists " +
                           "RESTART IDENTITY CASCADE;",
                           transaction))
                {
                    truncate.ExecuteNonQuery();
                }

                foreach (string table in new[]
                         {
                             "florists", "orders", "bouquets", "deliveries", "inventory"
                         })
                {
                    using var copy = CreateCommand(
                        $"INSERT INTO \"{_schema}\".{table} " +
                        $"SELECT * FROM \"{source._schema}\".{table};",
                        transaction);
                    copy.ExecuteNonQuery();
                }

                ResetIdentitySequence("Orders", transaction);
                ResetIdentitySequence("Deliveries", transaction);
                transaction.Commit();
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }
    }
    
    public string GetStateFingerprint()
    {
        lock (_gate)
        {
            using var command = CreateCommand(
                $"""
                 SELECT jsonb_build_object(
                     'Florists', (SELECT jsonb_agg(to_jsonb(t) ORDER BY to_jsonb(t)::text) FROM "{_schema}".florists t),
                     'Orders', (SELECT jsonb_agg(to_jsonb(t) ORDER BY to_jsonb(t)::text) FROM "{_schema}".orders t),
                     'Bouquets', (SELECT jsonb_agg(to_jsonb(t) ORDER BY to_jsonb(t)::text) FROM "{_schema}".bouquets t),
                     'Deliveries', (SELECT jsonb_agg(to_jsonb(t) ORDER BY to_jsonb(t)::text) FROM "{_schema}".deliveries t),
                     'Inventory', (SELECT jsonb_agg(to_jsonb(t) ORDER BY to_jsonb(t)::text) FROM "{_schema}".inventory t)
                 )::text;
                 """);
            return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture)
                   ?? throw new InvalidOperationException("Не удалось сравнить состояние экземпляра.");
        }
    }

    public void SetAvailableBouquets(
        int count, string bouquetName = BusinessLogic.SharedBouquetName)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count), "Остаток не может быть отрицательным.");

        lock (_gate)
        {
            using var command = CreateCommand(
                """
                INSERT INTO Inventory (BouquetName, Available)
                VALUES (@name, @available)
                ON CONFLICT (BouquetName) DO UPDATE SET Available = EXCLUDED.Available;
                """);
            command.Parameters.AddWithValue("available", count);
            command.Parameters.AddWithValue("name", bouquetName);
            command.ExecuteNonQuery();
        }
    }

    public bool TryReserveBouquet(string bouquetName = BusinessLogic.SharedBouquetName)
    {
        lock (_gate)
            return DecreaseStock(bouquetName, null);
    }



    public Order CreateOrder(
        string customerName,
        string bouquetName,
        string deliveryAddress,
        DateTime scheduledAt)
    {
        lock (_gate)
        {
            EnsureConnected();
            using var transaction = _connection.BeginTransaction();
            Order order = InsertOrder(
                customerName, bouquetName, deliveryAddress, scheduledAt, transaction);
            transaction.Commit();
            return order;
        }
    }


    public Order PlaceOrder(
        string customerName,
        string bouquetName,
        string deliveryAddress,
        DateTime scheduledAt,
        bool useTransaction, 
        bool simulateFailure,
        Action<string>? log)
    {
        lock (_gate)
        {
            EnsureConnected();
            if (useTransaction)
            {
                using var transaction = _connection.BeginTransaction();
                try
                {
                    Order order = InsertOrder(
                        customerName, bouquetName, deliveryAddress, scheduledAt, transaction);
                    log?.Invoke("Operation 1 → SUCCESS (order created)");

                    if (simulateFailure)
                        throw new BusinessException("искусственная ошибка перед уменьшением остатка");

                    if (!DecreaseStock(bouquetName, transaction))
                        throw new BusinessException(
                            $"букет «{bouquetName}» закончился, мест больше нет");

                    log?.Invoke("Operation 2 → SUCCESS (stock updated)");
                    transaction.Commit();
                    log?.Invoke("COMMIT");
                    return order;
                }
                catch (Exception operationError)
                {
                    try
                    {
                        transaction.Rollback();
                        log?.Invoke("ROLLBACK");
                    }
                    catch (Exception rollbackError)
                    {
                        throw new BusinessException(
                            $"ошибка операции: {operationError.Message}; " +
                            $"не удалось выполнить ROLLBACK: {rollbackError.Message}");
                    }

                    throw;
                }
            }
           
            Order nonTransactionalOrder = InsertOrder(
                customerName, bouquetName, deliveryAddress, scheduledAt, null);
            log?.Invoke("Operation 1 → SUCCESS (order created)");

            if (simulateFailure)
                throw new BusinessException(
                    "искусственная ошибка перед уменьшением остатка; " +
                    "заказ остался в базе без соответствующего изменения остатка");

            if (!DecreaseStock(bouquetName, null))
                throw new BusinessException(
                    $"букет «{bouquetName}» закончился; " +
                    "заказ уже создан без изменения остатка");

            log?.Invoke("Operation 2 → SUCCESS (stock updated)");
            return nonTransactionalOrder;
        }
    }

    public Bouquet CustomizeBouquet(string bouquetId, IReadOnlyList<string> flowers)
    {
        lock (_gate)
        {
            if (!TryParseId(bouquetId, out long id))
                throw new BusinessException($"объект не найден: букет {bouquetId}.");

            using var command = CreateCommand(
                "UPDATE Bouquets SET FlowersJson = @flowers::jsonb WHERE Id = @id;");
            command.Parameters.AddWithValue("flowers", JsonSerializer.Serialize(flowers));
            command.Parameters.AddWithValue("id", id);

            if (command.ExecuteNonQuery() == 0)
                throw new BusinessException($"объект не найден: букет {bouquetId}.");
            return ReadBouquet(bouquetId)!;
        }
    }

  
public Florist AssignFlorist(string orderId, string floristName)
{
    lock (_gate)
    {
        if (!TryParseId(orderId, out long id))
            throw new BusinessException($"объект не найден: заказ {orderId}.");

        Florist? florist = null;

        using (var command = CreateCommand(
            "SELECT Id, Name FROM Florists WHERE lower(Name) = lower(@name);"))
        {
            command.Parameters.AddWithValue("name", floristName);

            using NpgsqlDataReader reader = command.ExecuteReader();

            if (reader.Read())
            {
                florist = new Florist
                {
                    Id = reader.GetString(0),
                    Name = reader.GetString(1)
                };
            }
        }

        if (florist is null)
            throw new BusinessException(
                $"флорист «{floristName}» отсутствует в доступном списке");

        using var updateCommand = CreateCommand(
            "UPDATE Orders SET FloristId = @floristId, Status = 'FloristAssigned' WHERE Id = @id;");

        updateCommand.Parameters.AddWithValue("floristId", florist.Id);
        updateCommand.Parameters.AddWithValue("id", id);

        if (updateCommand.ExecuteNonQuery() == 0)
            throw new BusinessException($"объект не найден: заказ {orderId}.");

        return florist;
    }
}


    public IReadOnlyCollection<Florist> GetFlorists()
    {
        lock (_gate)
        {
            var florists = new List<Florist>();
            using var command = CreateCommand("SELECT Id, Name FROM Florists ORDER BY Id;");
            using NpgsqlDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                florists.Add(new Florist
                {
                    Id = reader.GetString(0),
                    Name = reader.GetString(1)
                });
            }

            return florists;
        }
    }

    public Delivery ArrangeDelivery(string orderId)
    {
        lock (_gate)
        {
            EnsureConnected();
            if (!TryParseId(orderId, out long id))
                throw new BusinessException($"объект не найден: заказ {orderId}");

            using var transaction = _connection.BeginTransaction();
            string address;
            string? floristId;
            using (var orderCommand = CreateCommand(
                       "SELECT DeliveryAddress, FloristId FROM Orders WHERE Id = @id;",
                       transaction))
            {
                orderCommand.Parameters.AddWithValue("id", id);
                using NpgsqlDataReader reader = orderCommand.ExecuteReader();
                if (!reader.Read())
                    throw new BusinessException($"объект не найден: заказ {orderId}");

                address = reader.GetString(0);
                floristId = reader.IsDBNull(1) ? null : reader.GetString(1);
            }

            if (string.IsNullOrWhiteSpace(floristId))
                throw new BusinessException(
                    "невозможно организовать доставку: флорист еще не назначен");

            using var insertCommand = CreateCommand(
                """
                INSERT INTO Deliveries (OrderId, Address, Status)
                VALUES (@orderId, @address, 'Arranged')
                RETURNING Id;
                """,
                transaction);
            insertCommand.Parameters.AddWithValue("orderId", id);
            insertCommand.Parameters.AddWithValue("address", address);
            string deliveryId = Convert.ToString(
                insertCommand.ExecuteScalar(), CultureInfo.InvariantCulture)!;

            using var updateCommand = CreateCommand(
                "UPDATE Orders SET Status = 'DeliveryArranged' WHERE Id = @id;",
                transaction);
            updateCommand.Parameters.AddWithValue("id", id);
            updateCommand.ExecuteNonQuery();
            transaction.Commit();

            return new Delivery
            {
                Id = deliveryId,
                OrderId = orderId,
                Address = address,
                Status = "Arranged"
            };
        }
    }

    public IReadOnlyCollection<Order> GetOrders()
    {
        lock (_gate)
        {
            var orders = new List<Order>();
            using var command = CreateCommand(
                """
                SELECT o.Id, o.CustomerName, o.BouquetName, o.DeliveryAddress,
                       o.ScheduledAt, o.FloristId, o.Status, b.FlowersJson::text
                FROM Orders o
                JOIN Bouquets b ON b.OrderId = o.Id
                ORDER BY o.Id;
                """);
            using NpgsqlDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                string id = reader.GetInt64(0).ToString(CultureInfo.InvariantCulture);
                string? floristId = reader.IsDBNull(5) ? null : reader.GetString(5);
                List<string> flowers =
                    JsonSerializer.Deserialize<List<string>>(reader.GetString(7)) ?? new();
                orders.Add(new Order
                {
                    Id = id,
                    Customer = new Customer { Id = id, Name = reader.GetString(1) },
                    Bouquet = new Bouquet
                    {
                        Id = id,
                        Name = reader.GetString(2),
                        Flowers = flowers
                    },
                    DeliveryAddress = reader.GetString(3),
                    ScheduledAt = reader.GetDateTime(4),
                    FloristId = floristId,
                    Status = reader.GetString(6)
                });
            }

            return orders;
        }
    }

    public void Dispose()
    {
        try
        {
            if (_deleteSchemaOnDispose)
            {
                EnsureConnected();
                using var command = _connection.CreateCommand();
                command.CommandText = $"DROP SCHEMA IF EXISTS \"{_schema}\" CASCADE;";
                command.ExecuteNonQuery();
            }
        }
        finally
        {
            _connection.Dispose();
        }
    }

    private void InitializeSchema()
    {
        using var command = CreateCommand(
            """
            CREATE TABLE IF NOT EXISTS Florists (
                Id TEXT PRIMARY KEY,
                Name TEXT NOT NULL UNIQUE
            );
            CREATE TABLE IF NOT EXISTS Orders (
                Id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                CustomerName TEXT NOT NULL,
                BouquetName TEXT NOT NULL,
                DeliveryAddress TEXT NOT NULL,
                ScheduledAt TIMESTAMP WITHOUT TIME ZONE NOT NULL,
                FloristId TEXT NULL REFERENCES Florists(Id),
                Status TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Bouquets (
                Id BIGINT PRIMARY KEY,
                OrderId BIGINT NOT NULL UNIQUE REFERENCES Orders(Id) ON DELETE CASCADE,
                Name TEXT NOT NULL,
                FlowersJson JSONB NOT NULL DEFAULT '[]'::jsonb
            );
            CREATE TABLE IF NOT EXISTS Deliveries (
                Id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                OrderId BIGINT NOT NULL REFERENCES Orders(Id),
                Address TEXT NOT NULL,
                Status TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Inventory (
                BouquetName TEXT PRIMARY KEY,
                Available INTEGER NOT NULL CHECK (Available >= 0)
            );
            """);
        command.ExecuteNonQuery();

        using var seedFlorists = CreateCommand(
            """
            INSERT INTO Florists (Id, Name) VALUES
                ('1', 'Мария'), ('2', 'Елена'), ('3', 'Анна')
            ON CONFLICT (Id) DO NOTHING;
            """);
        seedFlorists.ExecuteNonQuery();

        using var seedInventory = CreateCommand(
            """
            INSERT INTO Inventory (BouquetName, Available) VALUES (@bouquet, 1)
            ON CONFLICT (BouquetName) DO NOTHING;
            """);
        seedInventory.Parameters.AddWithValue("bouquet", BusinessLogic.SharedBouquetName);
        seedInventory.ExecuteNonQuery();
    }

    private Order InsertOrder(
        string customerName,
        string bouquetName,
        string deliveryAddress,
        DateTime scheduledAt,
        NpgsqlTransaction? transaction)
    {
        using var orderCommand = CreateCommand(
            """
            INSERT INTO Orders
                (CustomerName, BouquetName, DeliveryAddress, ScheduledAt, Status)
            VALUES (@customer, @bouquet, @address, @scheduledAt, 'Created')
            RETURNING Id;
            """,
            transaction);
        orderCommand.Parameters.AddWithValue("customer", customerName);
        orderCommand.Parameters.AddWithValue("bouquet", bouquetName);
        orderCommand.Parameters.AddWithValue("address", deliveryAddress);
        orderCommand.Parameters.AddWithValue("scheduledAt", scheduledAt);
        string orderId = Convert.ToString(
            orderCommand.ExecuteScalar(), CultureInfo.InvariantCulture)!;
        long numericOrderId = ParseId(orderId);

        using var bouquetCommand = CreateCommand(
            "INSERT INTO Bouquets (Id, OrderId, Name) VALUES (@id, @orderId, @name);",
            transaction);
        bouquetCommand.Parameters.AddWithValue("id", numericOrderId);
        bouquetCommand.Parameters.AddWithValue("orderId", numericOrderId);
        bouquetCommand.Parameters.AddWithValue("name", bouquetName);
        bouquetCommand.ExecuteNonQuery();

        return new Order
        {
            Id = orderId,
            Customer = new Customer { Id = orderId, Name = customerName },
            Bouquet = new Bouquet { Id = orderId, Name = bouquetName },
            DeliveryAddress = deliveryAddress,
            ScheduledAt = scheduledAt,
            Status = "Created"
        };
    }

    private bool DecreaseStock(string bouquetName, NpgsqlTransaction? transaction)
    {
        using var command = CreateCommand(
            """
            UPDATE Inventory
            SET Available = Available - 1
            WHERE BouquetName = @name AND Available > 0;
            """,
            transaction);
        command.Parameters.AddWithValue("name", bouquetName);
        return command.ExecuteNonQuery() == 1;
    }

    private Bouquet? ReadBouquet(string bouquetId)
    {
        using var command = CreateCommand(
            "SELECT Name, FlowersJson::text FROM Bouquets WHERE Id = @id;");
        command.Parameters.AddWithValue("id", ParseId(bouquetId));
        using NpgsqlDataReader reader = command.ExecuteReader();
        if (!reader.Read())
            return null;

        return new Bouquet
        {
            Id = bouquetId,
            Name = reader.GetString(0),
            Flowers = JsonSerializer.Deserialize<List<string>>(reader.GetString(1)) ?? new()
        };
    }

    private NpgsqlCommand CreateCommand(string sql, NpgsqlTransaction? transaction = null)
    {
        EnsureConnected();
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        return command;
    }

    private void EnsureConnected()
    {
        if (_connection.State == ConnectionState.Open)
            return;

        if (_connection.State != ConnectionState.Closed)
            _connection.Close();

        _connection.Open();
        using var command = _connection.CreateCommand();
        command.CommandText = $"SET search_path TO \"{_schema}\";";
        command.ExecuteNonQuery();
    }

    private void ResetIdentitySequence(string table, NpgsqlTransaction transaction)
    {
        using var command = CreateCommand(
            $"""
             SELECT setval(
                 pg_get_serial_sequence('"{_schema}".{table.ToLowerInvariant()}', 'id'),
                 COALESCE(MAX(id), 1),
                 COUNT(*) > 0)
             FROM "{_schema}".{table.ToLowerInvariant()};
             """,
            transaction);
        command.ExecuteScalar();
    }

    private static long ParseId(string id) =>
        long.Parse(id, NumberStyles.None, CultureInfo.InvariantCulture);

    private static bool TryParseId(string id, out long numericId) =>
        long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out numericId) &&
        numericId > 0;
}
