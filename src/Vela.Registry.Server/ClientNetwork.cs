using System.Buffers.Binary;
using System.Net.Sockets;

namespace Vela.Registry.Server;

/// <summary>What counts as one client: an IPv4 address, or the /64 network that an IPv6 subscriber controls.</summary>
internal static class ClientNetwork
{
    public static ulong Of(HttpContext context)
    {
        if (context.Connection.RemoteIpAddress is not { } address)
        {
            return 0;
        }

        address = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        return address.AddressFamily == AddressFamily.InterNetwork ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt64BigEndian(bytes);
    }
}
