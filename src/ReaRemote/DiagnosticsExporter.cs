using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace ReaRemote;
internal static class DiagnosticsExporter
{
    public static void Export(string path, GallineroDeskSettings settings, int participants, int sessions)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("diagnostico.json");
        using var output = entry.Open();
        JsonSerializer.Serialize(output, new
        {
            CreatedAt = DateTimeOffset.UtcNow, Version = UpdateService.DisplayVersion,
            Windows = Environment.OSVersion.VersionString, Architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            Participants = participants, OutgoingSessions = sessions,
            Preferences = new { settings.AutomaticUpdates, settings.AutoStartWithWindows, settings.AvailableOnOpen, settings.AutomaticFileReception, settings.CloseToTray, settings.MaximumParticipants },
            RecentEvents = ConnectionHistoryStore.Load().Take(100).Select(e => new { e.OccurredAt, e.Direction, e.Result, e.Permissions })
        }, new JsonSerializerOptions { WriteIndented = true });
    }
}
