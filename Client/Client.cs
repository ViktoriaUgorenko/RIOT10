using System.Net.Sockets;
using System.Text;

namespace ClientApp;

public class Client
{
    private readonly string _host;
    private readonly int _port;

    public Client(string host, int port)
    {
        _host = host;
        _port = port;
    }

    public async Task<string> SendRequestAsync(string requestJson)
    {
        try
        {
            using var tcpClient = new TcpClient();
            await tcpClient.ConnectAsync(_host, _port);

            using NetworkStream stream = tcpClient.GetStream();

            byte[] requestBytes = Encoding.UTF8.GetBytes(requestJson + "\n");
            await stream.WriteAsync(requestBytes);

            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
            string? response = await reader.ReadLineAsync();

            if (string.IsNullOrWhiteSpace(response))
                throw new NetworkException("сервер вернул пустой ответ");

            return response;
        }
        catch (SocketException ex)
        {
            throw new ServerUnavailableException($"сервер {_host}:{_port} недоступен", ex);
        }
        catch (IOException ex)
        {
            throw new NetworkException("ошибка обмена данными с сервером", ex);
        }
    }
}

public class ServerUnavailableException : Exception
{
    public ServerUnavailableException(string message, Exception? inner = null) : base(message, inner) { }
}

public class NetworkException : Exception
{
    public NetworkException(string message, Exception? inner = null) : base(message, inner) { }
}

