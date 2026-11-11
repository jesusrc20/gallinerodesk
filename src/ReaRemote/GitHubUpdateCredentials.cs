using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ReaRemote;

// This file is local to the Windows user. No credential is part of a build or release.
internal static class GitHubUpdateCredentials
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("GallineroDesk.GitHubUpdates.v1");
    private static readonly SemaphoreSlim Gate = new(1, 1);
    internal static string CredentialPath => Path.Combine(AppDataPaths.LocalData, "github-updates.bin");

    public static async Task<string?> GetAsync(CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(CredentialPath))
            {
                try { return Unprotect(await File.ReadAllBytesAsync(CredentialPath, cancellationToken).ConfigureAwait(false)); }
                catch (CryptographicException) { /* A different Windows user cannot reuse this credential. */ }
            }
            return await ImportCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { Gate.Release(); }
    }

    public static async Task<bool> ImportAsync(CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await ImportCoreAsync(cancellationToken).ConfigureAwait(false) is not null; }
        finally { Gate.Release(); }
    }

    internal static byte[] Protect(string token) => ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);

    internal static string Unprotect(byte[] data)
    {
        var bytes = ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static async Task<string?> ImportCoreAsync(CancellationToken cancellationToken)
    {
        string? token = null;
        // Only already authenticated sessions are used. These commands cannot open a login prompt.
        foreach (var executable in FindExecutables("git.exe", @"C:\laragon\bin\git\bin\git.exe"))
        {
            var output = await RunAsync(executable, ["credential", "fill"],
                "protocol=https\nhost=github.com\npath=jesusrc20/gallinerodesk.git\n\n", cancellationToken).ConfigureAwait(false);
            token = output?.Split('\n').FirstOrDefault(line => line.StartsWith("password=", StringComparison.Ordinal))?[9..].Trim();
            if (!string.IsNullOrWhiteSpace(token)) break;
        }
        if (string.IsNullOrWhiteSpace(token))
        {
            foreach (var executable in FindExecutables("gh.exe"))
            {
                token = (await RunAsync(executable, ["auth", "token", "--hostname", "github.com"], null, cancellationToken).ConfigureAwait(false))?.Trim();
                if (!string.IsNullOrWhiteSpace(token)) break;
            }
        }
        if (string.IsNullOrWhiteSpace(token) || token.Contains('\r') || token.Contains('\n')) return null;
        Directory.CreateDirectory(AppDataPaths.LocalData);
        var temporary = CredentialPath + ".tmp";
        await File.WriteAllBytesAsync(temporary, Protect(token), cancellationToken).ConfigureAwait(false);
        File.Move(temporary, CredentialPath, true);
        return token;
    }

    private static IEnumerable<string> FindExecutables(string name, string? fallback = null)
    {
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        var candidates = directories.Where(directory => !string.IsNullOrWhiteSpace(directory))
            .Select(directory => Path.Combine(directory.Trim('"'), name));
        if (fallback is not null) candidates = candidates.Append(fallback);
        return candidates.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static async Task<string?> RunAsync(string executable, string[] arguments, string? input, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["GCM_INTERACTIVE"] = "Never";
        info.Environment["GCM_GUI_PROMPT"] = "0";
        using var process = new Process { StartInfo = info };
        try
        {
            if (!process.Start()) return null;
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            if (input is not null) await process.StandardInput.WriteAsync(input.AsMemory(), timeout.Token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            await error.ConfigureAwait(false); // Never log credential-manager output.
            var value = await output.ConfigureAwait(false);
            return process.ExitCode == 0 ? value : null;
        }
        catch (OperationCanceledException)
        {
            if (process.Id != 0 && !process.HasExited) process.Kill(true);
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }
}
