using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

<<<<<<< Updated upstream
=======
// "Broker admin ..." edits the tokens and accounts files and ends (see Accounts.cs)
if (args.Length >= 1 && args[0] == "admin") return AdminCli.Run(args.Skip(1).ToArray());

// Parse flags
bool openRegistration = false;
int argIndex = 0;
for (; argIndex < args.Length; argIndex++)
{
    if (args[argIndex] == "-open-registration")
    {
        openRegistration = true;
        Accounts.OpenRegistration = true;
    }
    else if (!args[argIndex].StartsWith("-"))
    {
        break;
    }
}

// Optional first non-flag argument: the port to listen on (default 5000), for example: dotnet run -- 5001
int port = 5000;
if (argIndex < args.Length && (!int.TryParse(args[argIndex], out port) || port < 1 || port > 65535))
{
    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] ERROR \"{args[argIndex]}\" is not a port number (1-65535). Usage: dotnet run -- [port] [-open-registration]");
    return 1;
}

>>>>>>> Stashed changes
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddGrpc();
builder.WebHost.ConfigureKestrel(o => o.ListenAnyIP(5000, lo => lo.Protocols = HttpProtocols.Http2));
var app = builder.Build();
app.MapGrpcService<BrokerService>();
Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Tokens file: {Path.GetFullPath(BrokerService.TokensPath)} (read on every publish)");
<<<<<<< Updated upstream
app.Run();
=======
if (openRegistration)
    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Self-service registration ENABLED");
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
>>>>>>> Stashed changes
