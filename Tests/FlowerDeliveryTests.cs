using System.Text.Json;
using Npgsql;
using ServerApp;
using Xunit;

namespace Tests;

public class FlowerDeliveryTests
{
   
    [Fact]
    public void Lab5_ReplicationFailoverAndRecovery_KeepReplicasConsistent()
    {
        string connectionString = Environment.GetEnvironmentVariable(
            "FLOWER_DELIVERY_CONNECTION_STRING")
            ?? throw new InvalidOperationException(
                "Для тестов задайте FLOWER_DELIVERY_CONNECTION_STRING.");
        string schema = $"flower_lab5_{Guid.NewGuid():N}";

        try
        {
            using var businessLogic = new BusinessLogic(
                connectionString, schema, deleteSchemaOnDispose: false);
            var handler = new RequestHandler(businessLogic);
            var logMessages = new List<string>();
            businessLogic.ReservationLog += (_, args) => logMessages.Add(args.Message);

            using JsonDocument initialStatus = JsonDocument.Parse(
                handler.Handle("{\"operation\":\"GetReplicationStatus\",\"data\":{}}"));
            JsonElement initialData = initialStatus.RootElement.GetProperty("data");
            Assert.Equal("AVAILABLE", initialData.GetProperty("primary").GetString());
            Assert.Equal("AVAILABLE", initialData.GetProperty("replica").GetString());
            Assert.True(initialData.GetProperty("synchronized").GetBoolean());

            string setInitialStock = handler.Handle(
                "{\"operation\":\"SetStock\",\"data\":{\"available\":10}}");
            Assert.True(JsonDocument.Parse(setInitialStock).RootElement
                .GetProperty("success").GetBoolean());

            string addRoses = handler.Handle(
                "{\"operation\":\"SetStock\",\"data\":{\"bouquetName\":\"Розы\",\"available\":5}}");
            Assert.True(JsonDocument.Parse(addRoses).RootElement
                .GetProperty("success").GetBoolean());
            using (JsonDocument inventoryJson = JsonDocument.Parse(
                       handler.Handle("{\"operation\":\"GetStock\",\"data\":{}}")))
            {
                JsonElement inventory = inventoryJson.RootElement.GetProperty("data")
                    .GetProperty("inventory");
                Assert.Contains(inventory.EnumerateArray(), item =>
                    item.GetProperty("bouquetName").GetString() == "Розы" &&
                    item.GetProperty("available").GetInt32() == 5);
            }
            using (JsonDocument inventoryStatus = JsonDocument.Parse(
                       handler.Handle("{\"operation\":\"GetReplicationStatus\",\"data\":{}}")))
            {
                JsonElement statusData = inventoryStatus.RootElement.GetProperty("data");
                foreach (string instance in new[] { "primaryInventory", "replicaInventory" })
                {
                    JsonElement stock = statusData.GetProperty(instance);
                    Assert.Contains(stock.EnumerateArray(), item =>
                        item.GetProperty("bouquetName").GetString() == "Ромашки" &&
                        item.GetProperty("available").GetInt32() == 10);
                    Assert.Contains(stock.EnumerateArray(), item =>
                        item.GetProperty("bouquetName").GetString() == "Розы" &&
                        item.GetProperty("available").GetInt32() == 5);
                }
            }

            string failover = handler.Handle(
                "{\"operation\":\"SetInstanceAvailability\",\"data\":{\"instance\":\"Primary\",\"available\":false}}");
            Assert.True(JsonDocument.Parse(failover).RootElement
                .GetProperty("success").GetBoolean());

            string readFromReplica = handler.Handle(
                "{\"operation\":\"GetStock\",\"data\":{}}");
            using (JsonDocument readJson = JsonDocument.Parse(readFromReplica))
            {
                Assert.True(readJson.RootElement.GetProperty("success").GetBoolean());
                Assert.Equal("Replica", readJson.RootElement.GetProperty("instance").GetString());
                Assert.Equal(10, readJson.RootElement.GetProperty("data")
                    .GetProperty("available").GetInt32());
            }

            string updateOnReplica = handler.Handle(
                "{\"operation\":\"SetStock\",\"data\":{\"available\":7}}");
            using (JsonDocument updateJson = JsonDocument.Parse(updateOnReplica))
            {
                Assert.True(updateJson.RootElement.GetProperty("success").GetBoolean());
                Assert.Equal("Replica", updateJson.RootElement.GetProperty("instance").GetString());
            }
            Assert.Contains(logMessages, message => message == "GetStock → Primary CHECK");
            Assert.Contains(logMessages, message => message == "SetStock → Replica CHECK");
            Assert.Contains(logMessages, message => message == "Replica → AVAILABLE");
            Assert.Contains(logMessages, message => message == "Failover → START");


            string createOrder = handler.Handle(
                "{\"operation\":\"CreateOrder\",\"data\":{\"customerName\":\"Анна\",\"bouquetName\":\"Ромашки\",\"deliveryAddress\":\"Минск\",\"scheduledAt\":\"2026-10-05 10:00\"}}");
            string orderId;
            using (JsonDocument orderJson = JsonDocument.Parse(createOrder))
            {
                Assert.True(orderJson.RootElement.GetProperty("success").GetBoolean());
                Assert.Equal("Replica", orderJson.RootElement.GetProperty("instance").GetString());
                orderId = orderJson.RootElement.GetProperty("data")
                    .GetProperty("orderId").GetString()!;
            }
            Assert.Contains(
                businessLogic.PubSub.Logs,
                entry => entry.EventType == FlowerDeliveryEventTypes.OrderCreated &&
                         entry.Component == "PUBLISHER" &&
                         entry.Result == "SUCCESS");

            string assignFlorist = handler.Handle(
                $"{{\"operation\":\"AssignFlorist\",\"data\":{{\"orderId\":\"{orderId}\",\"floristName\":\"Мария\"}}}}");
            Assert.True(JsonDocument.Parse(assignFlorist).RootElement
                .GetProperty("success").GetBoolean());
            string arrangeDelivery = handler.Handle(
                $"{{\"operation\":\"ArrangeDelivery\",\"data\":{{\"orderId\":\"{orderId}\"}}}}");
            Assert.True(JsonDocument.Parse(arrangeDelivery).RootElement
                .GetProperty("success").GetBoolean());
            Assert.Contains(
                businessLogic.PubSub.Logs,
                entry => entry.EventType == FlowerDeliveryEventTypes.DeliveryArranged &&
                         entry.Component == "PUBLISHER" &&
                         entry.Result == "SUCCESS");

            using JsonDocument divergentStatus = JsonDocument.Parse(
                handler.Handle("{\"operation\":\"GetReplicationStatus\",\"data\":{}}"));
            JsonElement divergentData = divergentStatus.RootElement.GetProperty("data");
            Assert.Equal(JsonValueKind.Null, divergentData.GetProperty("synchronized").ValueKind);
            Assert.Equal(JsonValueKind.Null, divergentData.GetProperty("primaryInventory").ValueKind);
            Assert.Contains(divergentData.GetProperty("replicaInventory").EnumerateArray(), item =>
                item.GetProperty("bouquetName").GetString() == "Ромашки" &&
                item.GetProperty("available").GetInt32() == 7);

            handler.Handle(
                "{\"operation\":\"SetInstanceAvailability\",\"data\":{\"instance\":\"Primary\",\"available\":true}}");
            using JsonDocument recoveredStatus = JsonDocument.Parse(
                handler.Handle("{\"operation\":\"GetReplicationStatus\",\"data\":{}}"));
            JsonElement recoveredData = recoveredStatus.RootElement.GetProperty("data");
            Assert.True(recoveredData.GetProperty("synchronized").GetBoolean());
            foreach (string instance in new[] { "primaryInventory", "replicaInventory" })
            {
                Assert.Contains(recoveredData.GetProperty(instance).EnumerateArray(), item =>
                    item.GetProperty("bouquetName").GetString() == "Ромашки" &&
                    item.GetProperty("available").GetInt32() == 7);
            }
            Assert.Contains(
                logMessages,
                message => message == "Recovery synchronization → START (Replica → Primary)");
            Assert.Contains(
                logMessages,
                message => message == "Recovery synchronization → SUCCESS");


            using JsonDocument synchronizedOrders = JsonDocument.Parse(
                handler.Handle("{\"operation\":\"GetOrders\",\"data\":{}}"));
            JsonElement orders = synchronizedOrders.RootElement.GetProperty("data")
                .GetProperty("orders");
            Assert.Single(orders.EnumerateArray());
            Assert.Equal(
                "DeliveryArranged",
                orders[0].GetProperty("status").GetString());

            string orderRoses = handler.Handle(
                "{\"operation\":\"PlaceOrder\",\"data\":{\"customerName\":\"Ольга\",\"bouquetName\":\"Розы\",\"deliveryAddress\":\"Минск\",\"scheduledAt\":\"2026-10-07 12:00\"}}");
            using (JsonDocument rosesOrderJson = JsonDocument.Parse(orderRoses))
            {
                Assert.True(rosesOrderJson.RootElement.GetProperty("success").GetBoolean());
                Assert.Equal(4, rosesOrderJson.RootElement.GetProperty("data")
                    .GetProperty("available").GetInt32());
            }

            string nextOrder = handler.Handle(
                "{\"operation\":\"CreateOrder\",\"data\":{\"customerName\":\"Елена\",\"bouquetName\":\"Розы\",\"deliveryAddress\":\"Гродно\",\"scheduledAt\":\"2026-10-06 11:00\"}}");
            Assert.True(JsonDocument.Parse(nextOrder).RootElement
                .GetProperty("success").GetBoolean());
            using JsonDocument afterNextOrder = JsonDocument.Parse(
                handler.Handle("{\"operation\":\"GetReplicationStatus\",\"data\":{}}"));
            Assert.True(afterNextOrder.RootElement.GetProperty("data")
                .GetProperty("synchronized").GetBoolean());

            handler.Handle(
                "{\"operation\":\"SetInstanceAvailability\",\"data\":{\"instance\":\"Replica\",\"available\":false}}");
            string primaryUpdate = handler.Handle(
                "{\"operation\":\"SetStock\",\"data\":{\"available\":6}}");
            using (JsonDocument primaryUpdateJson = JsonDocument.Parse(primaryUpdate))
            {
                Assert.True(primaryUpdateJson.RootElement.GetProperty("success").GetBoolean());
                Assert.Equal("Primary", primaryUpdateJson.RootElement
                    .GetProperty("instance").GetString());
            }

            handler.Handle(
                "{\"operation\":\"SetInstanceAvailability\",\"data\":{\"instance\":\"Replica\",\"available\":true}}");
            using JsonDocument replicaRecovered = JsonDocument.Parse(
                handler.Handle("{\"operation\":\"GetReplicationStatus\",\"data\":{}}"));
            Assert.True(replicaRecovered.RootElement.GetProperty("data")
                .GetProperty("synchronized").GetBoolean());
            foreach (string instance in new[] { "primaryInventory", "replicaInventory" })
            {
                Assert.Contains(replicaRecovered.RootElement.GetProperty("data")
                    .GetProperty(instance).EnumerateArray(), item =>
                    item.GetProperty("bouquetName").GetString() == "Ромашки" &&
                    item.GetProperty("available").GetInt32() == 6);
            }

            handler.Handle(
                "{\"operation\":\"SetInstanceAvailability\",\"data\":{\"instance\":\"Replica\",\"available\":false}}");
            handler.Handle(
                "{\"operation\":\"SetInstanceAvailability\",\"data\":{\"instance\":\"Primary\",\"available\":false}}");
            using JsonDocument bothUnavailable = JsonDocument.Parse(
                handler.Handle("{\"operation\":\"GetStock\",\"data\":{}}"));
            Assert.False(bothUnavailable.RootElement.GetProperty("success").GetBoolean());
            Assert.Contains("недоступны", bothUnavailable.RootElement
                .GetProperty("error").GetString());
        }
        finally
        {
            using var connection = new NpgsqlConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                $"DROP SCHEMA IF EXISTS \"{schema}_replica\" CASCADE; " +
                $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE;";
            command.ExecuteNonQuery();
        }
    }

}
