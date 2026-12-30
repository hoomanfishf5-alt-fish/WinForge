using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace WinForge.Core;

public static class DnsBenchmark
{
    public static byte[] BuildQuery(string host, ushort id)
    {
        var b = new List<byte> { (byte)(id >> 8), (byte)id, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in host.Split('.'))
        {
            b.Add((byte)label.Length);
            b.AddRange(System.Text.Encoding.ASCII.GetBytes(label));
        }
        b.AddRange([0, 0, 1, 0, 1]);
        return [.. b];
    }

    /// <summary>Median round trip in milliseconds, or null if the server never answered.</summary>
    public static async Task<double?> MeasureAsync(string server, int samples = 5, CancellationToken ct = default)
    {
        var times = new List<double>();
        string[] hosts = ["example.com", "microsoft.com", "wikipedia.org", "github.com", "cloudflare.com"];
        for (var i = 0; i < samples; i++)
        {
            using var udp = new UdpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(1000);
            var id = (ushort)Random.Shared.Next(1, ushort.MaxValue);
            try
            {
                udp.Connect(IPAddress.Parse(server), 53);
                var watch = Stopwatch.StartNew();
                await udp.SendAsync(BuildQuery(hosts[i % hosts.Length], id), timeout.Token);
                var reply = (await udp.ReceiveAsync(timeout.Token)).Buffer;
                if (reply.Length >= 12 && reply[0] == (byte)(id >> 8) && reply[1] == (byte)id)
                    times.Add(watch.Elapsed.TotalMilliseconds);
            }
            catch (Exception e) when (e is SocketException || (e is OperationCanceledException && !ct.IsCancellationRequested)) { }
        }
        if (times.Count == 0) return null;
        times.Sort();
        return times[times.Count / 2];
    }
}
