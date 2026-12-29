using KestrelSlots;

var dir = Path.Combine(Path.GetTempPath(), "kestrel-slots-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
try
{
    var c = new SlotConfig(6101, 6102, "/health", "caddy", Path.Combine(dir, "Caddyfile"),
        Path.Combine(dir, "upstream.caddy"), 6100);
    File.WriteAllText(c.Caddyfile, "fixture only");
    int passed = 0;
    void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("FAIL: " + name);
        Console.WriteLine("PASS: " + name);
        passed++;
    }
    void Reset() => File.WriteAllText(c.UpstreamFile, c.Fragment("blue"));
    Reset();
    var fake = new FakeRuntime();
    var manager = new SlotManager(c, fake);
    Check(manager.Current() == "blue", "Recognize active slot");
    var result = await manager.Promote("green", false);
    Check(result.Success && manager.Current() == "blue" && fake.Calls == 0 &&
        !File.Exists(c.UpstreamFile + ".lock"), "Plan makes no changes or runtime calls");
    fake = new FakeRuntime { UnhealthyPort = c.GreenPort };
    result = await new SlotManager(c, fake).Promote("green", true);
    Check(!result.Success && manager.Current() == "blue" && fake.Reloads == 0, "Unhealthy target refused");
    fake = new FakeRuntime { FailValidation = true };
    result = await new SlotManager(c, fake).Promote("green", true);
    Check(!result.Success && manager.Current() == "blue" && fake.Reloads == 0, "Invalid configuration restored");
    fake = new FakeRuntime();
    result = await new SlotManager(c, fake).Promote("green", true);
    Check(result.Success && manager.Current() == "green" && fake.Reloads == 1, "Successful promotion");
    Reset();
    fake = new FakeRuntime { FailFirstReload = true };
    result = await new SlotManager(c, fake).Promote("green", true);
    Check(!result.Success && !result.RecoveryRequired && manager.Current() == "blue" &&
        fake.Reloads == 2, "Reload failure restores previous route");
    fake = new FakeRuntime { FailEveryReload = true };
    result = await new SlotManager(c, fake).Promote("green", true);
    Check(!result.Success && result.RecoveryRequired && manager.Current() == "blue", "Unverified rollback is escalated");
    fake = new FakeRuntime { FailProxyAfterReload = true, ProxyPort = c.ProxyPort };
    result = await new SlotManager(c, fake).Promote("green", true);
    Check(!result.Success && !result.RecoveryRequired && manager.Current() == "blue" &&
        fake.Reloads == 2, "Post-promotion health failure rolls back");
    File.WriteAllText(c.UpstreamFile, "unexpected configuration");
    try { _ = manager.Current(); throw new Exception("Unexpected fragment was accepted"); }
    catch (InvalidOperationException) { Check(true, "Unknown fragment rejected"); }
    try { (c with { GreenPort = c.BluePort }).Validate(); throw new Exception("Duplicate port accepted"); }
    catch (InvalidOperationException) { Check(true, "Duplicate ports rejected"); }
    var originalOutput = Console.Out;
    using var aboutOutput = new StringWriter();
    int aboutExitCode;
    try
    {
        Console.SetOut(aboutOutput);
        aboutExitCode = await KestrelSlots.Program.Main(["--about"]);
    }
    finally { Console.SetOut(originalOutput); }
    var about = aboutOutput.ToString();
    Check(aboutExitCode == 0 && about.Contains("https://www.linkedin.com/in/andersonboatto/") &&
        about.Contains("https://www.instagram.com/andersonboatto/") &&
        about.Contains("https://discord.gg/AM5tEruF48"), "About shows maintainer and community links");
    Console.WriteLine($"{passed} checks passed.");
    return 0;
}
finally { Directory.Delete(dir, recursive: true); }

sealed class FakeRuntime : IRuntime
{
    public int Calls { get; private set; }
    public int Reloads { get; private set; }
    public int UnhealthyPort { get; init; }
    public int ProxyPort { get; init; }
    public bool FailValidation { get; init; }
    public bool FailFirstReload { get; init; }
    public bool FailEveryReload { get; init; }
    public bool FailProxyAfterReload { get; init; }

    public Task<bool> Healthy(Uri endpoint)
    {
        Calls++;
        return Task.FromResult(endpoint.Port != UnhealthyPort &&
            !(FailProxyAfterReload && endpoint.Port == ProxyPort && Reloads == 1));
    }
    public Task<bool> Validate() { Calls++; return Task.FromResult(!FailValidation); }
    public Task<bool> Reload()
    {
        Calls++; Reloads++;
        return Task.FromResult(!FailEveryReload && !(FailFirstReload && Reloads == 1));
    }
}
