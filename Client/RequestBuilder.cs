using System.Text.Json;

namespace ClientApp;

public class RequestBuilder
{
    public string BuildCreateOrder()
    {
        Console.Write("имя клиента: ");
        string customerName = Console.ReadLine() ?? "";

        Console.Write("название букета: ");
        string bouquetName = Console.ReadLine() ?? "";

        Console.Write("адрес доставки: ");
        string address = Console.ReadLine() ?? "";

        Console.Write("дата и время доставки (yyyy-MM-dd HH:mm): ");
        string scheduledAt = Console.ReadLine() ?? "";

        return Serialize("CreateOrder", new
        {
            customerName,
            bouquetName,
            deliveryAddress = address,
            scheduledAt
        });
    }

    public string BuildPlaceOrder(bool useTransaction)
    {
        Console.Write("имя клиента: ");
        string customerName = Console.ReadLine() ?? "";

        Console.Write("название букета: ");
        string bouquetName = Console.ReadLine() ?? "";

        Console.Write("адрес доставки: ");
        string address = Console.ReadLine() ?? "";

        Console.Write("дата и время доставки (yyyy-MM-dd HH:mm): ");
        string scheduledAt = Console.ReadLine() ?? "";

        Console.Write("искусственно вызвать ошибку после создания заказа? (д/н): ");
        bool simulateFailure = string.Equals(
            Console.ReadLine()?.Trim(), "д", StringComparison.OrdinalIgnoreCase);

        string operation = useTransaction ? "PlaceOrder" : "PlaceOrderWithoutTransaction";
        return Serialize(operation, new
        {
            customerName,
            bouquetName,
            deliveryAddress = address,
            scheduledAt,
            simulateFailure
        });
    }

    public string BuildCustomizeBouquet()
    {
        Console.Write("ID букета: ");
        string bouquetId = Console.ReadLine() ?? "";

        Console.Write("цветы через запятую: ");
        string flowersText = Console.ReadLine() ?? "";

        string[] flowers = flowersText
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return Serialize("CustomizeBouquet", new { bouquetId, flowers });
    }

    public string BuildAssignFlorist(IReadOnlyList<string> floristNames)
    {
        Console.Write("ID заказа: ");
        string orderId = Console.ReadLine() ?? "";

        Console.WriteLine("доступные флористы:");
        for (int i = 0; i < floristNames.Count; i++)
            Console.WriteLine($"{i + 1}. {floristNames[i]}");

        Console.Write("выберите флориста по номеру: ");
        bool validChoice = int.TryParse(Console.ReadLine(), out int choice) &&
                           choice >= 1 && choice <= floristNames.Count;

        string floristName = validChoice ? floristNames[choice - 1] : "";

        return Serialize("AssignFlorist", new { orderId, floristName });
    }

    public string BuildArrangeDelivery()
    {
        Console.Write("ID заказа: ");
        string orderId = Console.ReadLine() ?? "";

        return Serialize("ArrangeDelivery", new { orderId });
    }

    public string BuildReserveBouquet()
    {
        Console.Write("название букета (по умолчанию «Ромашки»): ");
        string bouquetName = Console.ReadLine() ?? "";
        if (string.IsNullOrWhiteSpace(bouquetName))
            bouquetName = "Ромашки";

        return Serialize("ReserveBouquet", new { bouquetName });
    }

    public string BuildSetStock()
    {
        Console.Write("название букета: ");
        string bouquetName = Console.ReadLine() ?? "";

        Console.Write("новый остаток: ");
        bool parsed = int.TryParse(Console.ReadLine(), out int available);
        return Serialize("SetStock", new
        {
            bouquetName,
            available = parsed ? available : -1
        });
    }

    private static string Serialize(string operation, object data)
    {
        return JsonSerializer.Serialize(new { operation, data });
    }
}
