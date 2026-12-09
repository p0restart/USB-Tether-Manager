using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace UsbTetherManager;

internal sealed record ProbeResult(bool Gateway, int PublicReachable, int PublicTotal, bool? Dns, string Details);

internal static class NetworkProbe
{
    private static readonly IPEndPoint[] PublicTargets =
    [
        new(IPAddress.Parse("223.5.5.5"), 443),
        new(IPAddress.Parse("119.29.29.29"), 53),
        new(IPAddress.Parse("1.1.1.1"), 443),
        new(IPAddress.Parse("8.8.8.8"), 443)
    ];
    private static readonly string[] DnsNames = ["www.baidu.com", "www.microsoft.com"];

    public static async Task<ProbeResult> RunAsync(UsbAdapter adapter, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(2000));
        var gateway = Task.Run(() => PingGateway(adapter), token);
        var publicProbes = PublicTargets.Select(endpoint => TcpAsync(adapter, endpoint, deadline.Token)).ToArray();
        var dnsProbes = adapter.Dns.SelectMany(server => DnsNames.Select(name => DnsAsync(adapter, server, name, deadline.Token))).ToArray();
        var publicResults = await Task.WhenAll(publicProbes).ConfigureAwait(false);
        var dnsResults = await Task.WhenAll(dnsProbes).ConfigureAwait(false);
        var gatewayOk = await gateway.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return new(gatewayOk, publicResults.Count(result => result.Ok), PublicTargets.Length,
            dnsResults.Length == 0 ? null : dnsResults.Any(result => result.Ok),
            $"网关 ICMP {adapter.Gateway}={(gatewayOk ? "响应" : "无响应")}；公网 TCP " +
            string.Join(" / ", publicResults.Select(result => result.Detail)) +
            "；DNS " + (dnsResults.Length == 0 ? "无 IPv4 DNS 服务器" : string.Join(" / ", dnsResults.Select(result => result.Detail))));
    }

    private static Socket BoundSocket(UsbAdapter adapter, SocketType type, ProtocolType protocol)
    {
        var socket = new Socket(AddressFamily.InterNetwork, type, protocol);
        try
        {
            const SocketOptionName unicastInterface = (SocketOptionName)31; // Windows IP_UNICAST_IF
            socket.SetSocketOption(SocketOptionLevel.IP, unicastInterface, IPAddress.HostToNetworkOrder(adapter.Index));
            socket.Bind(new IPEndPoint(adapter.Address!, 0));
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<(bool Ok, string Detail)> TcpAsync(UsbAdapter adapter, IPEndPoint endpoint, CancellationToken token)
    {
        try
        {
            using var socket = BoundSocket(adapter, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(endpoint, token).ConfigureAwait(false);
            return (true, $"{endpoint}=通");
        }
        catch (SocketException ex) { return (false, $"{endpoint}={ex.SocketErrorCode}"); }
        catch (OperationCanceledException) { return (false, $"{endpoint}=超时"); }
    }

    private static async Task<(bool Ok, string Detail)> DnsAsync(UsbAdapter adapter, IPAddress address, string name, CancellationToken token)
    {
        var target = $"{address}/{name}";
        try
        {
            using var socket = BoundSocket(adapter, SocketType.Dgram, ProtocolType.Udp);
            await socket.ConnectAsync(new IPEndPoint(address, 53), token).ConfigureAwait(false);
            var query = BuildDnsQuery(name);
            await socket.SendAsync(query.AsMemory(), SocketFlags.None, token).ConfigureAwait(false);
            var buffer = new byte[1232];
            var size = await socket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, token).ConfigureAwait(false);
            return HasDnsAnswer(query, buffer.AsSpan(0, size)) ? (true, $"{target}=通") : (false, $"{target}=无有效应答");
        }
        catch (SocketException ex) { return (false, $"{target}={ex.SocketErrorCode}"); }
        catch (OperationCanceledException) { return (false, $"{target}=超时"); }
    }

    internal static byte[] BuildDnsQuery(string name)
    {
        using var query = new MemoryStream();
        query.Write(RandomNumberGenerator.GetBytes(2));
        query.Write([0x01, 0, 0, 1, 0, 0, 0, 0, 0, 0]); // Recursion desired, one question.
        foreach (var label in name.Split('.'))
        {
            query.WriteByte((byte)label.Length);
            query.Write(Encoding.ASCII.GetBytes(label));
        }
        query.Write([0, 0, 1, 0, 1]); // Root label, A, IN.
        return query.ToArray();
    }

    internal static bool HasDnsAnswer(ReadOnlySpan<byte> query, ReadOnlySpan<byte> response)
    {
        if (response.Length <= query.Length || !query[..2].SequenceEqual(response[..2]) ||
            (response[2] & 0xFA) != 0x80 || (response[3] & 0x0F) != 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(response[4..]) != 1)
            return false;
        if (!query[12..].SequenceEqual(response[12..query.Length]))
            return false;
        var answers = BinaryPrimitives.ReadUInt16BigEndian(response[6..]);
        var offset = query.Length;
        for (var i = 0; i < answers; i++)
        {
            if (!SkipDnsName(response, ref offset) || response.Length - offset < 10)
                return false;
            var type = BinaryPrimitives.ReadUInt16BigEndian(response[offset..]);
            var recordClass = BinaryPrimitives.ReadUInt16BigEndian(response[(offset + 2)..]);
            var length = BinaryPrimitives.ReadUInt16BigEndian(response[(offset + 8)..]);
            offset += 10;
            if (response.Length - offset < length)
                return false;
            if (type == 1 && recordClass == 1 && length == 4)
                return true;
            offset += length;
        }
        return false;
    }

    private static bool SkipDnsName(ReadOnlySpan<byte> response, ref int offset)
    {
        while (offset < response.Length)
        {
            var length = response[offset++];
            if (length == 0)
                return true;
            if ((length & 0xC0) == 0xC0)
            {
                if (offset >= response.Length)
                    return false;
                offset++;
                return true;
            }
            if (length > 63 || response.Length - offset < length)
                return false;
            offset += length;
        }
        return false;
    }

    private static bool PingGateway(UsbAdapter adapter)
    {
        var handle = IcmpCreateFile();
        if (handle == new IntPtr(-1))
            return false;
        try
        {
            var data = new byte[] { 0, 1, 2, 3 };
            var reply = new byte[128];
            var source = BitConverter.ToUInt32(adapter.Address!.GetAddressBytes());
            var target = BitConverter.ToUInt32(adapter.Gateway!.GetAddressBytes());
            return IcmpSendEcho2Ex(handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, source, target, data,
                (ushort)data.Length, IntPtr.Zero, reply, (uint)reply.Length, 1000) != 0 &&
                BitConverter.ToUInt32(reply, 4) == 0;
        }
        finally { IcmpCloseHandle(handle); }
    }

    [DllImport("iphlpapi.dll")]
    private static extern IntPtr IcmpCreateFile();

    [DllImport("iphlpapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IcmpCloseHandle(IntPtr handle);

    [DllImport("iphlpapi.dll")]
    private static extern uint IcmpSendEcho2Ex(IntPtr handle, IntPtr completionEvent, IntPtr apc, IntPtr context,
        uint source, uint destination, byte[] data, ushort dataLength, IntPtr options, [Out] byte[] reply,
        uint replyLength, uint timeout);
}
