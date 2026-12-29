using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KestrelSlots;

public sealed record SlotConfig(int BluePort, int GreenPort, string HealthPath,
    string CaddyExecutable, string Caddyfile, string UpstreamFile, int ProxyPort)
{
    public static SlotConfig Load(string file)
    {
        var full = Path.GetFullPath(file);
        var config = JsonSerializer.Deserialize<SlotConfig>(File.ReadAllText(full),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Missing configuration.");
        var directory = Path.GetDirectoryName(full)!;
        if (string.IsNullOrWhiteSpace(config.Caddyfile) || string.IsNullOrWhiteSpace(config.UpstreamFile))
            throw new InvalidOperationException("Caddyfile and upstream file are required.");
        config = config with
        {
            Caddyfile = Path.GetFullPath(config.Caddyfile, directory),
            UpstreamFile = Path.GetFullPath(config.UpstreamFile, directory),
            CaddyExecutable = string.IsNullOrWhiteSpace(config.CaddyExecutable) ? "" :
                Path.IsPathRooted(config.CaddyExecutable) ? config.CaddyExecutable :
                config.CaddyExecutable.Contains('/') || config.CaddyExecutable.Contains('\\')
                    ? Path.GetFullPath(config.CaddyExecutable, directory) : config.CaddyExecutable
        };
        config.Validate();
        return config;
    }

    public void Validate()
    {
        var ports = new[] { BluePort, GreenPort, ProxyPort };
        if (ports.Any(p => p is < 1 or > 65535) || ports.Distinct().Count() != 3)
            throw new InvalidOperationException("Choose three distinct valid TCP ports.");
        if (HealthPath is null || !Regex.IsMatch(HealthPath, @"^/[A-Za-z0-9/_-]*$") || HealthPath.StartsWith("//"))
            throw new InvalidOperationException("Health path must be a simple absolute HTTP path.");
        if (string.IsNullOrWhiteSpace(CaddyExecutable))
            throw new InvalidOperationException("A Caddy executable is required.");
        if (string.Equals(Caddyfile, UpstreamFile, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException("The Caddyfile and managed fragment must be different files.");
    }

    public int Port(string slot) => slot switch
    {
        "blue" => BluePort, "green" => GreenPort,
        _ => throw new ArgumentException("Slot must be blue or green.")
    };

    public Uri Endpoint(int port) => new($"http://127.0.0.1:{port}{HealthPath}");
    public string Fragment(string slot) => $"reverse_proxy 127.0.0.1:{Port(slot)}\n";
    public string Active(string content) =>
        content.Trim() == Fragment("blue").Trim() ? "blue" :
        content.Trim() == Fragment("green").Trim() ? "green" :
        throw new InvalidOperationException("Unrecognized managed upstream fragment; refusing to change it.");
}

public interface IRuntime
{
    Task<bool> Healthy(Uri endpoint);
    Task<bool> Validate();
    Task<bool> Reload();
}

public sealed class CaddyRuntime(SlotConfig config) : IRuntime, IDisposable
{
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(3) };

    public void Dispose() => http.Dispose();

    public async Task<bool> Healthy(Uri endpoint)
    {
        for (var i = 0; i < 5; i++)
        {
            try
            {
                using var response = await http.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead);
                if (response.StatusCode == HttpStatusCode.OK) return true;
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }
            if (i < 4) await Task.Delay(TimeSpan.FromSeconds(1));
        }
        return false;
    }

    public Task<bool> Validate() => Run("validate");
    public Task<bool> Reload() => Run("reload");

    private async Task<bool> Run(string action)
    {
        var start = new ProcessStartInfo(config.CaddyExecutable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(config.Caddyfile)!
        };
        foreach (var arg in new[] { action, "--config", config.Caddyfile, "--adapter", "caddyfile" })
            start.ArgumentList.Add(arg);
        try
        {
            using var process = Process.Start(start);
            if (process is null) return false;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return false;
            }
            await Task.WhenAll(stdout, stderr);
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
        catch (IOException) { return false; }
    }
}

public sealed record PromotionResult(bool Success, bool RecoveryRequired, string Message);

public sealed class SlotManager(SlotConfig config, IRuntime runtime)
{
    public string Current() => config.Active(File.ReadAllText(config.UpstreamFile));

    public async Task<PromotionResult> Promote(string target, bool apply)
    {
        config.Validate();
        _ = config.Port(target);
        if (!apply)
        {
            var current = Current();
            return new(true, false, $"Plan only: {current} -> {target}. No files or services changed.");
        }

        // Never unlink the lock file: concurrent processes may already hold an open handle.
        using var gate = new FileStream(config.UpstreamFile + ".lock", FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        var original = File.ReadAllText(config.UpstreamFile);
        var source = config.Active(original);
        if (source == target) return new(true, false, "Requested slot already selected; no changes made.");
        if (!File.Exists(config.Caddyfile)) return new(false, false, "Caddyfile not found.");
        if (!await runtime.Healthy(config.Endpoint(config.Port(source))) ||
            !await runtime.Healthy(config.Endpoint(config.ProxyPort)))
            return new(false, false, "Current slot or proxy is unhealthy; refusing automatic cutover.");
        if (!await runtime.Healthy(config.Endpoint(config.Port(target))))
            return new(false, false, "Target is unhealthy; active slot unchanged.");

        bool reloadAttempted = false;
        try
        {
            ReplaceFragment(config.Fragment(target));
            if (!await runtime.Validate())
                throw new InvalidOperationException("Caddy configuration validation failed.");
            reloadAttempted = true;
            if (!await runtime.Reload())
                throw new InvalidOperationException("Caddy reload failed.");
            if (!await runtime.Healthy(config.Endpoint(config.ProxyPort)))
                throw new InvalidOperationException("Proxy health check failed.");
            return new(true, false, $"Promoted {target}; previous slot remains running.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            try
            {
                ReplaceFragment(original);
                if (reloadAttempted &&
                    (!await runtime.Validate() || !await runtime.Reload() ||
                     !await runtime.Healthy(config.Endpoint(config.ProxyPort))))
                    return new(false, true, "Cutover failed; automatic recovery could not be verified. Inspect Caddy.");
                return new(false, false, "Cutover failed; previous configuration restored.");
            }
            catch (Exception recovery) when (recovery is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                return new(false, true, "Cutover failed and prior fragment could not be restored. Manual recovery required.");
            }
        }
    }

    private void ReplaceFragment(string content)
    {
        var temp = config.UpstreamFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, content);
            File.Move(temp, config.UpstreamFile, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            Console.WriteLine("kestrel-slots status <config.json>\nkestrel-slots promote <config.json> <blue|green> [--apply]\nkestrel-slots --about");
            return 0;
        }
        if (args.Length == 1 && args[0] is "--about" or "about")
        {
            Console.WriteLine("Kestrel Slots — maintained by Anderson Martins Boatto (MIT)");
            Console.WriteLine("GitHub: https://github.com/AndersonBoatto/kestrel-slots");
            Console.WriteLine("LinkedIn: https://www.linkedin.com/in/andersonboatto/");
            Console.WriteLine("Instagram: https://www.instagram.com/andersonboatto/");
            Console.WriteLine("Discord (Boatto Code): https://discord.gg/AM5tEruF48");
            return 0;
        }
        try
        {
            if (args[0] == "status" && args.Length == 2)
            {
                var config = SlotConfig.Load(args[1]);
                using var runtime = new CaddyRuntime(config);
                Console.WriteLine($"Selected slot (on disk): {new SlotManager(config, runtime).Current()}");
                return 0;
            }
            if (args[0] == "promote" && (args.Length == 3 || args.Length == 4 && args[3] == "--apply"))
            {
                var config = SlotConfig.Load(args[1]);
                using var runtime = new CaddyRuntime(config);
                var result = await new SlotManager(config, runtime).Promote(args[2], args.Length == 4);
                Console.WriteLine(result.Message);
                return result.Success ? 0 : result.RecoveryRequired ? 3 : 1;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or JsonException or NotSupportedException)
        {
            Console.Error.WriteLine("Operation refused: invalid configuration, inaccessible files, or another operation is running.");
            return 1;
        }
        Console.Error.WriteLine("Invalid arguments. Run --help.");
        return 2;
    }
}
