using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace LANbuddy;

internal static class InterfaceDatagram
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Buffer
    {
        public uint Length;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public IntPtr Destination;
        public int DestinationLength;
        public IntPtr Buffers;
        public uint Count;
        public Buffer Control;
        public uint Flags;
    }

    // WSACMSGHDR followed by IN_PKTINFO. Only the IPv4 address is in network byte order.
    [StructLayout(LayoutKind.Sequential)]
    private struct PacketInfo
    {
        public nuint Length;
        public int Level;
        public int Type;
        public uint Address;
        public uint Index;
    }

    [DllImport("Ws2_32.dll", SetLastError = true)]
    private static extern int WSASendMsg(SafeSocketHandle socket, ref Message message, uint flags,
        out uint bytes, IntPtr overlapped, IntPtr completion);

    public static void Send(Socket socket, byte[] data, IPEndPoint destination, IPAddress source, int index)
    {
        if (index <= 0 || source.AddressFamily != AddressFamily.InterNetwork || source.Equals(IPAddress.Any) ||
            destination.AddressFamily != AddressFamily.InterNetwork) throw new ArgumentException(T("Ungültige IPv4-Schnittstelle.", "Invalid IPv4 interface."));
        var endpoint = destination.Serialize();
        int header = Marshal.SizeOf<Buffer>();
        int control = Marshal.SizeOf<PacketInfo>();
        var block = Marshal.AllocHGlobal(header + control + endpoint.Size + data.Length);
        try
        {
            var address = block + header + control;
            var payload = address + endpoint.Size;
            for (int i = 0; i < endpoint.Size; i++) Marshal.WriteByte(address, i, endpoint[i]);
            Marshal.Copy(data, 0, payload, data.Length);
            Marshal.StructureToPtr(new Buffer { Length = (uint)data.Length, Data = payload }, block, false);
            Marshal.StructureToPtr(new PacketInfo
            {
                Length = (nuint)control, Level = (int)SocketOptionLevel.IP, Type = (int)SocketOptionName.PacketInformation,
                Address = BitConverter.ToUInt32(source.GetAddressBytes()), Index = (uint)index
            }, block + header, false);
            var message = new Message
            {
                Destination = address, DestinationLength = endpoint.Size, Buffers = block, Count = 1,
                Control = new Buffer { Data = block + header, Length = (uint)control }
            };
            if (WSASendMsg(socket.SafeHandle, ref message, 0, out var sent, IntPtr.Zero, IntPtr.Zero) != 0)
                throw new SocketException(Marshal.GetLastWin32Error());
            if (sent != data.Length) throw new IOException(T("UDP-Datagramm unvollständig gesendet.", "Incomplete UDP datagram sent."));
        }
        finally { Marshal.FreeHGlobal(block); }
    }
}
