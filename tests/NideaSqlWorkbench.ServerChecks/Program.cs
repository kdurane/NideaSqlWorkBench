using System.Diagnostics;
using NideaSqlWorkbench.ServerChecks;

// See README.md. Without --one this only starts a process per server and part, and collects what they say.
var parts = new Dictionary<string, Action<CheckContext>>
{
    ["tables"] = TableEditorChecks.Run,
    ["editor"] = SqlEditorChecks.Run,
    ["grid"] = GridChecks.Run,
    ["objects"] = ObjectChecks.Run,
    ["dump"] = DumpChecks.Run,
    ["import"] = ImportChecks.Run,
    ["bytes"] = DumpBytesChecks.Run,
    ["safety"] = SafetyChecks.Run,
    ["users"] = UserChecks.Run,
    ["tools"] = CoreToolChecks.Run,
    ["ssh"] = SshChecks.Run,
    ["pages"] = PageChecks.Run,
    ["ui-close"] = UiChecks.RunClose,
    ["ui-editor"] = UiChecks.RunEditor,
    ["ui-server"] = UiChecks.RunServerPages,
    ["ui-schema"] = UiChecks.RunPages,
    ["ui-dialogs"] = UiChecks.RunDialogs,
};

if (args is ["--one", var onePort, var onePart])
{
    var c = new CheckContext(int.Parse(onePort), onePart);
    try { parts[onePart](c); }
    catch (Exception e) { c.Check("finished without an exception", false, e.ToString()); }
    c.CleanUp();
    c.Dispose();   // Exit doesn't run a using's
    Environment.Exit(c.Failed == 0 ? 0 : 1);
}

var ports = args.Where(a => int.TryParse(a, out _)).ToList();
var wanted = args.Where(parts.ContainsKey).ToList();
var verbose = args.Contains("-v");
if (ports.Count == 0 || args.Any(a => a != "-v" && !ports.Contains(a) && !wanted.Contains(a)))
{
    Console.WriteLine($"Usage: ServerChecks port... [{string.Join('|', parts.Keys)}]... [-v]");
    return 2;
}

var runs = ports.SelectMany(port => (wanted.Count > 0 ? wanted : [.. parts.Keys.Where(p => p != "ssh")]).Select(part => RunOneAsync(port, part))).ToList();
var failed = 0;
foreach (var run in runs)
{
    var (name, ok, output) = await run;
    if (!ok) failed++;
    var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {name}: {lines.Count(l => l.StartsWith("  ok"))} checks passed");
    foreach (var l in lines.Where(l => verbose || (!ok && !l.StartsWith("  ok")))) Console.WriteLine(l);
}
return failed;

static async Task<(string Name, bool Ok, string Output)> RunOneAsync(string port, string part)
{
    var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var a in new[] { typeof(CheckContext).Assembly.Location, "--one", port, part }) start.ArgumentList.Add(a);
    using var p = Process.Start(start)!;
    var output = p.StandardOutput.ReadToEndAsync();
    var errors = p.StandardError.ReadToEndAsync();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
    var late = "";
    try { await p.WaitForExitAsync(timeout.Token); }
    catch (OperationCanceledException)
    {
        p.Kill(entireProcessTree: true);
        late = "\n  FAIL not finished after 60 seconds";
    }
    return ($"{port} {part}", late.Length == 0 && p.ExitCode == 0, await output + await errors + late);
}
