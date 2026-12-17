using System.Diagnostics;
using System.Text.Json;
using ClientApp;
using Npgsql;
using ServerApp;
using Xunit;

namespace Tests;

public class ContainerReadinessTests
{
    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("{\"operation\":\"Unknown\",\"data\":{}}")]
    [InlineData("{\"operation\":\"CreateOrder\",\"data\":{\"customerName\":\"Анна\"}}")]
    public void InvalidAndMalformedRequestsReturnStructuredErrors(string request)
    {
        using BusinessLogic businessLogic = CreateBusinessLogic();
        var handler = new RequestHandler(businessLogic);

        using JsonDocument response = JsonDocument.Parse(handler.Handle(request));

        Assert.False(response.RootElement.GetProperty("success").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(
            response.RootElement.GetProperty("error").GetString()));
    }

    [Fact]
    public void ValidRequestExecutesThroughRequestHandler()
    {
        using BusinessLogic businessLogic = CreateBusinessLogic();
        var handler = new RequestHandler(businessLogic);

        using JsonDocument response = JsonDocument.Parse(
            handler.Handle("{\"operation\":\"GetStock\",\"data\":{}}"));

        Assert.True(response.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("Ромашки", response.RootElement.GetProperty("data")
            .GetProperty("bouquet").GetString());
    }

    [Fact]
    public async Task UnavailableServerReturnsClientNetworkError()
    {
        var client = new Client("127.0.0.1", GetUnusedPort());

        await Assert.ThrowsAsync<ServerUnavailableException>(
            () => client.SendRequestAsync("{\"operation\":\"GetStock\",\"data\":{}}"));
    }

    [Fact]
    public void UnavailableDatabaseProducesClearConfigurationError()
    {
        Assert.Throws<NpgsqlException>(() =>
            new BusinessLogic(
                "Host=127.0.0.1;Port=1;Database=missing;Username=none;Password=none;" +
                "Timeout=1;Command Timeout=1",
                $"flower_bad_db_{Guid.NewGuid():N}",
                deleteSchemaOnDispose: false));
    }

    [Fact]
    public void ContainerCommandsAreAvailableForIntegrationChecks()
    {
        if (!IsCommandAvailable("docker"))
            return;

        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "docker",
            Arguments = "compose config --quiet",
            WorkingDirectory = GetWorkspaceRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        });

        Assert.NotNull(process);
        string error = process!.StandardError.ReadToEnd();
        process.WaitForExit();

        Assert.True(process.ExitCode == 0, $"Docker Compose config failed: {error}");
    }

    [Fact]
    public async Task LoadGetStockRequestsCompleteSuccessfully()
    {
        using BusinessLogic businessLogic = CreateBusinessLogic();
        var handler = new RequestHandler(businessLogic);
        const int requestCount = 100;

        string[] responses = await Task.WhenAll(
            Enumerable.Range(0, requestCount).Select(index =>
                Task.Run(() => handler.Handle(
                    "{\"operation\":\"GetStock\",\"data\":{}}",
                    clientId: index + 1))));

        Assert.Equal(requestCount, responses.Length);
        Assert.All(responses, response =>
        {
            using JsonDocument json = JsonDocument.Parse(response);
            Assert.True(json.RootElement.GetProperty("success").GetBoolean());
        });
    }

    private static BusinessLogic CreateBusinessLogic()
    {
        string connectionString = Environment.GetEnvironmentVariable(
            "FLOWER_DELIVERY_CONNECTION_STRING")
            ?? throw new InvalidOperationException(
                "Для тестов задайте FLOWER_DELIVERY_CONNECTION_STRING.");
        string schema = $"flower_test_{Guid.NewGuid():N}";

        return new BusinessLogic(
            connectionString, schema, deleteSchemaOnDispose: true);
    }

    private static int GetUnusedPort()
    {
        using var listener = new System.Net.Sockets.TcpListener(
            System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static bool IsCommandAvailable(string command)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "where",
                Arguments = command,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            });
            process?.WaitForExit();
            return process?.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static string GetWorkspaceRoot()
    {
        DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DistributedSystem.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }

        return Environment.CurrentDirectory;
    }
}
