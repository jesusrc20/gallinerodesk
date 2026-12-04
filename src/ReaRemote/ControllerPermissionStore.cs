using System.IO;
namespace ReaRemote;
internal sealed record AuthorizedController(string Fingerprint, string Name, string? Code, string? RemoteEndpoint = null);
internal sealed record ControllerPermissionEntry(string Fingerprint, string Name, string? Code, SessionPermissions? Permissions, DateTimeOffset LastSeenAt)
{
    public override string ToString() => Name + (Code is null ? "" : " · " + ConnectionRequestWindow.FormatCode(Code));
}
internal sealed class ControllerPermissionStore
{
    public static ControllerPermissionStore Default { get; } = new(Path.Combine(AppDataPaths.LocalData, "controller-permissions.json"));
    private readonly string _path; private readonly object _gate = new();
    public ControllerPermissionStore(string path) => _path = path;
    public IReadOnlyList<ControllerPermissionEntry> Load() { lock (_gate) return JsonFile.Load(_path, () => new List<ControllerPermissionEntry>()); }
    public SessionPermissions? GetPermissions(string? fingerprint)
    {
        if (fingerprint is null) return null;
        var normalized = SessionIdentity.NormalizeFingerprint(fingerprint);
        lock (_gate) return Load().FirstOrDefault(e => e.Fingerprint == normalized)?.Permissions;
    }
    public void Remember(AuthorizedController controller)
    {
        var fingerprint = SessionIdentity.NormalizeFingerprint(controller.Fingerprint);
        if (!UpdateClient.IsHash(fingerprint)) return;
        lock (_gate)
        {
            var entries = Load().ToList(); var existing = entries.FindIndex(e => e.Fingerprint == fingerprint);
            var item = new ControllerPermissionEntry(fingerprint, LocalDiscovery.CleanName(controller.Name), LocalDiscovery.ValidCode(controller.Code) ? controller.Code : null, existing >= 0 ? entries[existing].Permissions : null, DateTimeOffset.UtcNow);
            if (existing >= 0) entries[existing] = item;
            else if (entries.Count < 512) entries.Add(item);
            JsonFile.Save(_path, entries);
        }
    }
    public void SetPermissions(string fingerprint, SessionPermissions? permissions)
    {
        lock (_gate)
        {
            var entries = Load().ToList(); var index = entries.FindIndex(e => e.Fingerprint == SessionIdentity.NormalizeFingerprint(fingerprint));
            if (index < 0) throw new InvalidOperationException("Este equipo todavía no ha completado una conexión autenticada.");
            entries[index] = entries[index] with { Permissions = permissions }; JsonFile.Save(_path, entries);
        }
    }
}
