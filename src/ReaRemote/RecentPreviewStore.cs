using System.IO;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;
namespace ReaRemote;
internal static class RecentPreviewStore
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Modified, BitmapSource Image)> Cache = new();
    private static string FilePath(string code)
    { if (!LocalDiscovery.ValidCode(code)) throw new ArgumentException("Código no válido."); return Path.Combine(AppDataPaths.LocalData, "previews", code + ".dat"); }
    public static async Task SaveAsync(string code, BitmapSource frozenSnapshot)
    {
        await Task.Run(() =>
        {
            var scale = Math.Min(1, Math.Min(400d / frozenSnapshot.PixelWidth, 225d / frozenSnapshot.PixelHeight));
            var image = new TransformedBitmap(frozenSnapshot, new System.Windows.Media.ScaleTransform(scale, scale)); image.Freeze();
            var encoder = new JpegBitmapEncoder { QualityLevel = 65 }; encoder.Frames.Add(BitmapFrame.Create(image));
            using var output = new MemoryStream(); encoder.Save(output); var jpeg = output.ToArray();
            try
            {
                var encrypted = ProtectedData.Protect(jpeg, null, DataProtectionScope.CurrentUser);
                var path = FilePath(code); Directory.CreateDirectory(Path.GetDirectoryName(path)!); var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { File.WriteAllBytes(temporary, encrypted); File.Move(temporary, path, true); } finally { if (File.Exists(temporary)) File.Delete(temporary); }
                Cache.TryRemove(code, out _);
            }
            finally { CryptographicOperations.ZeroMemory(jpeg); }
        }).ConfigureAwait(false);
    }
    public static BitmapSource? Read(string code)
    {
        try
        {
            var path = FilePath(code); if (!File.Exists(path)) return null;
            var modified = File.GetLastWriteTimeUtc(path); if (Cache.TryGetValue(code, out var cached) && cached.Modified == modified) return cached.Image;
            var encrypted = File.ReadAllBytes(path); if (encrypted.Length > 2_000_000) return null;
            var jpeg = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            try { using var stream = new MemoryStream(jpeg); var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream; image.EndInit(); image.Freeze(); if (Cache.Count > 128) Cache.Clear(); Cache[code] = (modified, image); return image; }
            finally { CryptographicOperations.ZeroMemory(jpeg); }
        }
        catch (Exception error) when (error is IOException or CryptographicException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException) { return null; }
    }
    public static void Remove(string code) { Cache.TryRemove(code, out _); var path = FilePath(code); if (File.Exists(path)) File.Delete(path); }
}
