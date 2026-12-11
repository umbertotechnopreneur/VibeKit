using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private static ObsConnectionSettings ReadManualObsConnection(string address, int port, string password)
    {
        // OBS shows a LAN address even for a server on this PC. Accept that literal
        // only when Windows owns it, and keep the actual connection on loopback.
        static IEnumerable<IPAddress> LocalAddresses() => NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses).Select(item => item.Address);
        return new(NormalizeLocalObsHost(address, LocalAddresses), port, password);
    }

    internal static string NormalizeLocalObsHost(string host, Func<IEnumerable<IPAddress>> localAddresses)
    {
        host = host.Trim();
        if (!IPAddress.TryParse(host, out var address) || IPAddress.IsLoopback(address)) return host;
        if (!localAddresses().Contains(address)) return host; // Shared validation rejects non-local addresses.
        return (address.AddressFamily == AddressFamily.InterNetwork ? IPAddress.Loopback : IPAddress.IPv6Loopback).ToString();
    }

    internal static string ConnectionErrorMessage(Exception error, bool manual)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is AuthenticationException)
                return "Check the server password in OBS and enter it under Manual connection.";
            if (cause is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
                return manual ? "No server answered on this port. Check the port and enable the WebSocket server in OBS."
                    : "Open OBS and enable its WebSocket server, then reconnect.";
        }
        return error switch
        {
            ArgumentOutOfRangeException => "Enter a whole port number from 1 to 65535.",
            ArgumentException { ParamName: nameof(ObsConnectionSettings.Host) } => "Use localhost or an IP address of this PC.",
            JsonException or IOException or UnauthorizedAccessException when !manual =>
                "Could not read OBS connection settings. Check OBS or use Manual connection.",
            InvalidOperationException => error.Message,
            _ => "Could not connect. Check OBS WebSocket settings and try again."
        };
    }
}
