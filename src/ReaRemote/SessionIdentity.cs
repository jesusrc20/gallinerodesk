using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ReaRemote;

internal sealed class SessionIdentity : IDisposable
{
    private SessionIdentity(X509Certificate2 certificate, string code)
    {
        Certificate = certificate;
        Code = code;
        Fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
    }

    public X509Certificate2 Certificate { get; }
    public string Code { get; }
    public string Fingerprint { get; }

    public static SessionIdentity Create()
    {
        return new SessionIdentity(PersistentDeviceIdentity.CreateCertificate(), PersistentDeviceIdentity.Code);
    }

    public static string NormalizeFingerprint(string value)
    {
        return new string(value.Where(Uri.IsHexDigit).Select(char.ToUpperInvariant).ToArray());
    }

    public static IReadOnlyList<string> GetLocalIpv4Addresses()
    {
        var result = NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up && adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
            .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address.Address))
            .Select(address => address.Address.ToString())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(address => address, StringComparer.Ordinal)
            .ToList();

        if (result.Count == 0)
        {
            result.Add("127.0.0.1");
        }
        return result;
    }

    public void Dispose()
    {
        Certificate.Dispose();
    }
}
