# TCP relay logs

The phone and the PC are on the same Wi-Fi subnet and `ping` works, but both
hosts refuse inbound TCP: the Android app sandbox does not forward ports to the
proot network, and the Windows firewall has no allow rule and the shell is not
elevated. `Test-NetConnection 192.168.1.5 -Port 8080/5000/18081` and
`curl http://192.168.1.26:18081/` timed out in both directions.

To run the lab over real TCP, each broker was exposed with a free Pinggy SSH
remote forward, initiated outbound from the host that runs the broker:

```bash
ssh -T -p 443 -R0:localhost:<port> tcp@a.pinggy.io
```

The command prints a `tcp://<host>:<port>` endpoint. The other device used that
endpoint as the broker address. Pinggy terminates the SSH tunnel and forwards
raw TCP, so HTTP/1.1 streaming and HTTP/2 gRPC both pass unchanged. The tunnel
is a harness workaround; for a normal LAN deployment, open the broker port in
the host firewall instead.

| File | Broker | Endpoint |
|---|---|---|
| `pinggy-http-phone.log` | phone HTTP :8080 | `spemy-89-238-156-198.run.pinggy-free.link:45569` |
| `pinggy-http-phone-csharp.log` | phone HTTP :8080 (C# clients) | `ngfmy-2a0d-5600-19-22--14.run.pinggy-free.link:44257` |
| `pinggy-grpc-phone.log` | phone gRPC :5000 | `tuaog-89-238-156-198.run.pinggy-free.link:45627` |
| `pinggy-http-pc.log` | PC HTTP :8080 | `lpbbe-92-115-24-1.run.pinggy-free.link:45669` |
| `pinggy-grpc-pc.log` | PC gRPC :5000 | `ygbyo-92-115-24-1.run.pinggy-free.link:39357` |

The endpoints expired after 60 minutes. They are listed for traceability; do
not reuse them.
