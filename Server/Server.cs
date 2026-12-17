using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ServerApp;

public class Server
{
    private readonly TcpListener _listener;
    private readonly RequestHandler _requestHandler;
    private int _clientCounter;

    public Server(int port, RequestHandler requestHandler)
    {
        _listener = new TcpListener(IPAddress.Any, port);
        _requestHandler = requestHandler;
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        _listener.Start();

        Console.WriteLine($"сервер запущен на порту {((IPEndPoint)_listener.LocalEndpoint).Port}");

        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            int clientId = Interlocked.Increment(ref _clientCounter);

            _ = Task.Run(
                () => ProcessClientAsync(client, clientId),
                CancellationToken.None);
        }
    }

    private async Task ProcessClientAsync(TcpClient client, int clientId)
    {
        using (client)
        {
            NetworkStream stream = client.GetStream();

            using var reader = new StreamReader(
                stream,
                Encoding.UTF8,
                leaveOpen: true
            );

            try
            {
                string? request = await reader.ReadLineAsync();

                if (string.IsNullOrWhiteSpace(request))
                    return;

                string response = _requestHandler.Handle(request, clientId);

                byte[] responseBytes =
                    Encoding.UTF8.GetBytes(response + "\n");

                await stream.WriteAsync(responseBytes);
            }
            catch (IOException)
            {
        
            }
            catch (ObjectDisposedException)
            {
   
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"ошибка обработки клиента {clientId}: {ex.Message}");

                try
                {
                    string safeMessage = ex.Message
                        .Replace("\\", "\\\\")
                        .Replace("\"", "\\\"");

                    string response =
                        $"{{\"success\":false,\"error\":\"ошибка сетевого взаимодействия: {safeMessage}\"}}\n";

                    byte[] responseBytes =
                        Encoding.UTF8.GetBytes(response);

                    await stream.WriteAsync(responseBytes);
                }
                catch (Exception responseError)
                {
                    Console.Error.WriteLine(
                        $"не удалось отправить ответ клиенту {clientId}: {responseError.Message}");
                }
            }
            finally
            {
                stream.Close();
            }
        }
    }
}