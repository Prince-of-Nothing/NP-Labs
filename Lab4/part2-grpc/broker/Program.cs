using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// "Broker admin ..." edits the tokens and accounts files and ends (see Accounts.cs)
if (args.Length >= 1 && args[0] == "admin") return AdminCli.Run(args.Skip(1).ToArray());

// Options: -addr host:port (default: every address, port 5000), -data folder, -tokens file,
// -subscribers file. The old form still works: the port as the only argument (dotnet run -- 5001).
// The files go to BrokerService through the environment variables it reads when it starts.
int port = 5000;
string listenHost = "";
for (int ai = 0; ai < args.Length; ai++)
{
    string opt = args[ai].TrimStart('-');
    if (args[ai].StartsWith("-") && args[ai].Length > 1)
    {
        if (ai + 1 >= args.Length || (opt != "addr" && opt != "data" && opt != "tokens" && opt != "subscribers"))
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] usage: Broker [-addr host:port] [-data folder] [-tokens file] [-subscribers file]   |   Broker [port]   |   Broker admin ...");
            return 2;
        }
        string value = args[++ai];
        if (opt == "addr")
        {
            int colon = value.LastIndexOf(':');
            if (!int.TryParse(colon < 0 ? value : value.Substring(colon + 1), out port) || port < 1 || port > 65535)
            {
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] ERROR \"{value}\" is not host:port with a port of 1-65535 (for example 0.0.0.0:5000).");
                return 1;
            }
            listenHost = colon < 0 ? "" : value.Substring(0, colon);
        }
        else if (opt == "data") Environment.SetEnvironmentVariable("BROKER_DATA", value);
        else if (opt == "tokens") Environment.SetEnvironmentVariable("TOKENS_FILE", value);
        else Environment.SetEnvironmentVariable("SUBSCRIBERS_FILE", value);
    }
    else if (!int.TryParse(args[ai], out port) || port < 1 || port > 65535)
    {
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] ERROR \"{args[ai]}\" is not a port number (1-65535). Usage: Broker [-addr host:port] | Broker [port]");
        return 1;
    }
}
// null = every address; otherwise the one address the broker listens on (for example 127.0.0.1)
System.Net.IPAddress bindIp = null;
if (listenHost is not ("" or "0.0.0.0" or "::" or "[::]" or "*"))
{
    if (listenHost == "localhost") bindIp = System.Net.IPAddress.Loopback;
    else if (!System.Net.IPAddress.TryParse(listenHost.Trim('[', ']'), out bindIp))
    {
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] ERROR \"{listenHost}\" is not an IP address (use 0.0.0.0 for every address).");
        return 1;
    }
}

// Claim the port before anything touches BrokerService: its static constructor loads the data
// folder and replays the journals (and cuts back a damaged last line), which a second broker
// started by mistake must never do to a folder that a running broker uses.
// The probe binds the way ListenAnyIP does below (dual-stack [::], or 0.0.0.0 without IPv6):
// an IPv4-only probe would not collide with a broker that holds [::] on Windows.
try
{
    System.Net.Sockets.TcpListener probe;
    if (bindIp != null)
    {
        probe = new System.Net.Sockets.TcpListener(bindIp, port);
        probe.Start();
    }
    else
    {
        try
        {
            probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.IPv6Any, port);
            probe.Server.DualMode = true;
            probe.Start();
        }
        catch (System.Net.Sockets.SocketException e) when (e.SocketErrorCode == System.Net.Sockets.SocketError.AddressFamilyNotSupported)
        {
            probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, port);
            probe.Start();
        }
    }
    probe.Stop();
}
catch (System.Net.Sockets.SocketException e)
{
    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] ERROR cannot listen on port {port}: {e.Message} (is another broker already using this port?)");
    return 1;
}

// No arguments for the builder: ASP.NET Core would read -addr and the other options as its own
// configuration switches and refuse them. The options are already handled above.
var builder = WebApplication.CreateBuilder();
builder.Services.AddGrpc();
builder.WebHost.ConfigureKestrel(o =>
{
    // Ping a silent client every 30 seconds and close the connection if the ping is not
    // answered, so a subscriber on a dead connection is removed.
    o.Limits.Http2.KeepAlivePingDelay = TimeSpan.FromSeconds(30);
    o.Limits.Http2.KeepAlivePingTimeout = TimeSpan.FromSeconds(10);
    if (bindIp == null) o.ListenAnyIP(port, lo => lo.Protocols = HttpProtocols.Http2);
    else o.Listen(bindIp, port, lo => lo.Protocols = HttpProtocols.Http2);
});
var app = builder.Build();
app.MapGrpcService<BrokerService>();
Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Tokens file: {Path.GetFullPath(BrokerService.TokensPath)} (read on every publish)");
app.Lifetime.ApplicationStarted.Register(() =>
    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] gRPC broker listening on {(bindIp == null ? "port" : bindIp + ":")}{port}"));
try
{
    app.Run();
}
catch (IOException e)
{
    // for example, the port is already in use
    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] ERROR cannot listen on port {port}: {e.Message} (is another broker already using this port?)");
    return 1;
}
return 0;
