using System.Net;
using System.Net.Sockets;
using Apps2Samsung.Models;

namespace Tailfin;

/// <summary>Finds devices on the phone's networks by a port that is open on them.</summary>
public static class TvFinder
{
    /// <summary>Addresses on <paramref name="networks"/> with one of <paramref name="ports"/> open.</summary>
    public static async Task<IReadOnlyList<string>> FindAsync(
        IEnumerable<LocalNetwork> networks, int[] ports, CancellationToken ct = default)
    {
        using var slots = new SemaphoreSlim(64);
        var found = await Task.WhenAll(networks
            .Where(n => !n.IsWan && n.IsPrivate)
            .SelectMany(Hosts).Distinct()
            .Select(async ip =>
            {
                foreach (var port in ports)
                {
                    await slots.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        if (await IsOpenAsync(ip, port, TimeSpan.FromSeconds(1), ct).ConfigureAwait(false))
                            return ip;
                    }
                    finally { slots.Release(); }
                }
                return null;
            })).ConfigureAwait(false);
        return found.OfType<string>().OrderBy(ip => IPAddress.Parse(ip).GetAddressBytes()[3]).ToList();
    }

    public static async Task<bool> IsOpenAsync(string ip, int port, TimeSpan timeout, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(IPAddress.Parse(ip), port, limit.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return false;
        }
    }

    /// <summary>The other addresses in the network; at most the /24 around the phone's own.</summary>
    internal static IEnumerable<string> Hosts(LocalNetwork network)
    {
        var own = ToNumber(network.Address);
        var mask = Math.Max(ToNumber(network.Mask), 0xFFFFFF00);
        for (var ip = (own & mask) + 1; ip < (own | ~mask); ip++)
            if (ip != own)
                yield return new IPAddress(new[] { (byte)(ip >> 24), (byte)(ip >> 16), (byte)(ip >> 8), (byte)ip }).ToString();
    }

    private static uint ToNumber(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }
}
