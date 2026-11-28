using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Encodings.Web;

namespace AoyuonDock.Backend;

public static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [STAThread]
    public static int Main(string[] args)
    {
        Native.SetProcessDpiAwarenessContext(new IntPtr(-4));
        Console.OutputEncoding = new UTF8Encoding(false);

        if (args.Contains("--help") || args.Contains("-h"))
        {
            PrintHelp();
            return 0;
        }

        if (args.Contains("--json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(TaskbarReader.Read(), JsonOptions));
            return 0;
        }

        if (args.Contains("--check"))
        {
            var snapshot = TaskbarReader.Read();
            var errors = Validate(snapshot);
            if (errors.Count > 0)
            {
                foreach (var error in errors) Console.Error.WriteLine("FAIL: " + error);
                return 1;
            }
            Console.WriteLine($"OK pinned={snapshot.Counts.Pinned} pinnedRunning={snapshot.Counts.PinnedRunning} running={snapshot.Counts.Running}");
            return 0;
        }

        if (args.Contains("--serve"))
        {
            var port = ReadPort(args);
            var server = new HttpApi(port);
            server.Run();
            return 0;
        }

        PrintHelp();
        return 0;
    }

    private static List<string> Validate(TaskbarSnapshot snapshot)
    {
        var errors = new List<string>();
        var runningIds = snapshot.Running.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        if (snapshot.Pinned.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != snapshot.Pinned.Count)
            errors.Add("duplicate pinned id");
        if (snapshot.Running.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count() != snapshot.Running.Count)
            errors.Add("duplicate running id");
        if (snapshot.Counts.Pinned != snapshot.Pinned.Count) errors.Add("counts.pinned mismatch");
        if (snapshot.Counts.Running != snapshot.Running.Count) errors.Add("counts.running mismatch");
        if (snapshot.Counts.System != snapshot.System.Count) errors.Add("counts.system mismatch");

        foreach (var pinned in snapshot.Pinned)
        {
            if (pinned.RunningWindowIds.Count == 0 && pinned.State != "pinned")
                errors.Add($"pinned {pinned.Id} has no windows but state={pinned.State}");
            if (pinned.RunningWindowIds.Count > 0 && pinned.State != "running")
                errors.Add($"pinned {pinned.Id} has windows but state={pinned.State}");
            foreach (var id in pinned.RunningWindowIds)
            {
                if (!runningIds.Contains(id)) errors.Add($"pinned {pinned.Id} references missing {id}");
                else if (snapshot.Running.First(r => r.Id == id).PinnedId != pinned.Id)
                    errors.Add($"running {id} pinnedId mismatch");
            }
        }

        var pinnedRunning = snapshot.Pinned.Count(p => p.State == "running");
        if (snapshot.Counts.PinnedRunning != pinnedRunning) errors.Add("counts.pinnedRunning mismatch");
        if (snapshot.Counts.PinnedOnly != snapshot.Pinned.Count - pinnedRunning) errors.Add("counts.pinnedOnly mismatch");
        if (snapshot.Counts.RunningUnpinned != snapshot.Running.Count(r => r.PinnedId == null))
            errors.Add("counts.runningUnpinned mismatch");
        return errors;
    }

    private static int ReadPort(string[] args)
    {
        var index = Array.IndexOf(args, "--port");
        if (index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], out var port)
            && port is >= 0 and <= 65535)
            return port;
        return 8765;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
Aoyuon-Dock backend

Usage:
  AoyuonDock.Backend --json
  AoyuonDock.Backend --check
  AoyuonDock.Backend --serve [--port 8765]

Endpoints:
  GET /api/taskbar   taskbar snapshot as JSON
  GET /health        health check
""");
    }
}

internal sealed class HttpApi
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly int _port;

    public HttpApi(int port)
    {
        _port = port;
    }

    public void Run()
    {
        var listener = new TcpListener(IPAddress.Loopback, _port);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        Console.WriteLine($"Aoyuon-Dock backend listening on http://127.0.0.1:{endpoint.Port}");
        Console.WriteLine($"  GET http://127.0.0.1:{endpoint.Port}/api/taskbar");
        Console.WriteLine("Press Ctrl+C to stop.");

        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            listener.Stop();
        };

        try
        {
            while (true)
            {
                var client = listener.AcceptTcpClient();
                _ = Task.Run(() => Handle(client));
            }
        }
        catch (SocketException) when (!listener.Server.IsBound)
        {
        }
        finally
        {
            listener.Stop();
        }
    }

    private static void Handle(TcpClient client)
    {
        using var _ = client;
        try
        {
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);

            var requestLine = reader.ReadLine();
            if (string.IsNullOrEmpty(requestLine)) return;

            string? line;
            do { line = reader.ReadLine(); } while (!string.IsNullOrEmpty(line));

            var parts = requestLine.Split(' ');
            if (parts.Length < 2) return;
            var path = parts[1];
            var queryIndex = path.IndexOf('?');
            var query = queryIndex >= 0 ? path[(queryIndex + 1)..] : "";
            path = queryIndex >= 0 ? path[..queryIndex] : path;

            string body;
            string status;
            string contentType;
            switch (path.TrimEnd('/'))
            {
                case "/api/taskbar":
                case "":
                    body = JsonSerializer.Serialize(TaskbarReader.Read(), JsonOptions);
                    status = "200 OK";
                    contentType = "application/json; charset=utf-8";
                    break;
                case "/health":
                    body = """{"ok":true,"service":"aoyuondock-backend"}""";
                    status = "200 OK";
                    contentType = "application/json; charset=utf-8";
                    break;
                default:
                    body = """{"error":"not_found"}""";
                    status = "404 Not Found";
                    contentType = "application/json; charset=utf-8";
                    break;
            }

            var bytes = Encoding.UTF8.GetBytes(body);
            var header = $"HTTP/1.1 {status}\r\n" +
                         $"Content-Type: {contentType}\r\n" +
                         $"Content-Length: {bytes.Length}\r\n" +
                         "Cache-Control: no-store\r\n" +
                         "Access-Control-Allow-Origin: *\r\n" +
                         "Connection: close\r\n\r\n";
            var headerBytes = Encoding.ASCII.GetBytes(header);
            stream.Write(headerBytes);
            stream.Write(bytes);
            stream.Flush();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"request failed: {ex.Message}");
        }
    }
}
