namespace ReaRemote;
internal static class CursorColors
{
    private static readonly string[] Palette = ["#2563EB", "#A21CAF", "#047857", "#C2410C", "#6D28D9", "#0E7490", "#BE123C", "#4D7C0F"];
    public static string For(string id) => Palette[(uint)StringComparer.Ordinal.GetHashCode(id) % Palette.Length];
}
