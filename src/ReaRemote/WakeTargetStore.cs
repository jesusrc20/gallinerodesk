using System.IO;
namespace ReaRemote;
internal sealed record WakeTarget(string Code, string Fingerprint, string MacAddress, DateTimeOffset SeenAt);
internal sealed class WakeTargetStore
{
    public static WakeTargetStore Default { get; } = new(Path.Combine(AppDataPaths.LocalData, "wake-targets.json"));
    private readonly string _path; private readonly object _gate = new();
    public WakeTargetStore(string path) => _path = path;
    public static bool ValidMac(string? mac)
    {
        var value = mac?.Replace(":", "").Replace("-", "");
        return value is { Length: 12 } && value.All(Uri.IsHexDigit) && value.Any(c => c != '0') && (Convert.ToByte(value[..2], 16) & 1) == 0;
    }
    public void Remember(LocalDeviceEndpoint endpoint, bool authenticated = false)
    {
        if (!LocalDiscovery.ValidCode(endpoint.Code) || !UpdateClient.IsHash(endpoint.Fingerprint) || !ValidMac(endpoint.MacAddress)) return;
        lock (_gate)
        {
            var items = JsonFile.Load(_path, () => new List<WakeTarget>()); var index = items.FindIndex(d => d.Code == endpoint.Code);
            if (index >= 0 && items[index].Fingerprint != endpoint.Fingerprint && !authenticated) return;
            if (index >= 0 && items[index].Fingerprint == endpoint.Fingerprint && items[index].MacAddress == endpoint.MacAddress && items[index].SeenAt > DateTimeOffset.UtcNow.AddHours(-6)) return;
            var item = new WakeTarget(endpoint.Code, endpoint.Fingerprint, endpoint.MacAddress!, DateTimeOffset.UtcNow);
            if (index >= 0) items[index] = item; else { if (items.Count >= 512) items.RemoveAt(0); items.Add(item); } JsonFile.Save(_path, items);
        }
    }
    public string? FindMac(string code) { lock (_gate) return JsonFile.Load(_path, () => new List<WakeTarget>()).FirstOrDefault(d => d.Code == code)?.MacAddress; }
}
