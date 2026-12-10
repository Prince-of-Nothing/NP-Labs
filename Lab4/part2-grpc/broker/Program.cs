using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// "Broker admin ..." edits the tokens and accounts files and ends (see Accounts.cs)
if (args.Length >= 1 && args[0] == "admin") return AdminCli.Run(args.Skip(1).ToArray());

// Optional first argument: the port to listen on (default 5000), for example: dotnet run -- 5001
int port = 5000;
if (args.Length >= 1 && (!int.TryParse(args[0], out port) || port < 1 || port > 65535))
{
    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] ERROR \"{args[0]}\" is not a port number (1-65535). Usage: dotnet run -- [port]");
    return 1;
}

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddGrpc();
builder.WebHost.ConfigureKestrel(o =>
{
    // Like the Go broker: ping a silent client every 30 seconds and close the connection if
    // the ping is not answered, so a subscriber on a dead connection is removed.
    o.Limits.Http2.KeepAlivePingDelay = TimeSpan.FromSeconds(30);
    o.Limits.Http2.KeepAlivePingTimeout = TimeSpan.FromSeconds(10);
    o.ListenAnyIP(port, lo => lo.Protocols = HttpProtocols.Http2);
});
var app = builder.Build();
app.MapGrpcService<BrokerService>();
Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Tokens file: {Path.GetFullPath(BrokerService.TokensPath)} (read on every publish)");
app.Lifetime.ApplicationStarted.Register(() =>
    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] gRPC broker listening on port {port}"));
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
