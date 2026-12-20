using AlekrythaeCore.Runtime;

// Exercise Core's maintained parser and launch plan without starting a renderer.

string root = Path.Combine(Path.GetTempPath(), "alek unity ' Türkçe " + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
string entry = Path.Combine(root, "JOA.alek");
int passed = 0;
void Check(string name, Action action) { action(); passed++; Console.WriteLine("PASS " + name); }
void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
void Reject(Action action)
{
    try { action(); } catch (Exception ex) when (ex is InvalidDataException || ex is FileNotFoundException) { return; }
    throw new Exception("Invalid launch input accepted.");
}
void Write(string header) => File.WriteAllText(entry, header + "\n(function(){ throw new Error('must not evaluate'); })();\n");
string header = "// alek.runtime = unity\n// alek.unity.player = Runtime/Unity/Alekrythae.Atlas.exe\n// alek.unity.arguments = []";
try
{
    Check("legacy .alek files preserve WebView2 routing without script evaluation", () =>
    {
        Write("// alek.window.fullscreen = true"); Assert(AlekRuntimeDirective.Read(entry) == null, "Legacy changed.");
        File.WriteAllText(entry, new string('x', 20000)); Assert(AlekRuntimeDirective.Read(entry) == null, "Large legacy script rejected.");
        Write("// alek.runtime = webview2"); Assert(AlekRuntimeDirective.Read(entry) == null, "Explicit legacy changed.");
    });
    Check("Unity metadata is bounded and cannot be duplicated, malformed or silently downgraded", () =>
    {
        foreach (string text in new[] { "// alek.runtime = unknown", header + "\n// alek.runtime = unity",
            "// alek.runtime = unity", "// alek.unity.player = x.exe", header.Replace("[]", "[3]"),
            header.Replace("[]", "[\"--alek-root\"]"), header + "\n// " + new string('x', 9000) })
        { Write(text); Reject(() => AlekRuntimeDirective.Read(entry)); }
    });
    Check("Unity targets are package-contained executables with a complete player bundle", () =>
    {
        foreach (string player in new[] { "../bad.exe", "/bad.exe", "C:/bad.exe", "https://host/bad.exe", "Runtime\\bad.exe", "Runtime//bad.exe", "bad.cmd" })
            Reject(() => UnityLaunchPlan.Create(entry, new AlekRuntimeDirective(player, Array.Empty<string>())));
        Write(header); Reject(() => UnityLaunchPlan.Create(entry, AlekRuntimeDirective.Read(entry)!));
        string folder = Path.Combine(root, "Runtime", "Unity"); Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Alekrythae.Atlas.exe"), "fixture");
        File.WriteAllText(Path.Combine(folder, "UnityPlayer.dll"), "fixture");
        Directory.CreateDirectory(Path.Combine(folder, "Alekrythae.Atlas_Data"));
        var plan = UnityLaunchPlan.Create(entry, AlekRuntimeDirective.Read(entry)!);
        Assert(plan.PackageRoot == root && plan.PlayerPath.EndsWith("Alekrythae.Atlas.exe"), "Wrong launch root.");
    });
    Check("spaces, Unicode, apostrophes and metacharacters remain literal arguments without a shell", () =>
    {
        var directive = new AlekRuntimeDirective("Runtime/Unity/Alekrythae.Atlas.exe", new[] { "$(must-stay-literal)", "a b", "x\"y" });
        var info = UnityLaunchPlan.Create(entry, directive).StartInfo();
        Assert(!info.UseShellExecute && info.WorkingDirectory == root, "Shell or wrong working directory.");
        Assert(info.ArgumentList[1] == entry && info.ArgumentList[3] == root && info.ArgumentList[4] == directive.Arguments[0], "Argument corruption.");
    });
    Check("WebView2 cannot inherit Unity options and runtime arguments cannot replace package identity", () =>
    {
        foreach (string text in new[] { header.Replace("unity\n", "webview2\n"),
            header.Replace("[]", "[null]"), header.Replace("[]", "[\"--alek-entry\"]"),
            header.Replace("[]", "[\"--ALEK-ROOT\"]"), header.Replace("[]", "\"not-an-array\"") })
        { Write(text); Reject(() => AlekRuntimeDirective.Read(entry)); }
    });
    Check("package roots remain distinct even when application filenames match", () =>
    {
        string otherRoot = Path.Combine(root, "other");
        Directory.CreateDirectory(otherRoot);
        string otherEntry = Path.Combine(otherRoot, "JOA.alek");
        File.WriteAllText(otherEntry, header);
        var directive = AlekRuntimeDirective.Read(otherEntry)!;
        Reject(() => UnityLaunchPlan.Create(otherEntry, directive));
        Assert(UnityLaunchPlan.Create(entry, directive).PackageRoot == root, "Package identity leaked.");
    });
    if (args.Length > 0) Check("the real generated .alek header, source manifest and deployed player agree", () =>
    {
        var directive = AlekRuntimeDirective.Read(args[0]) ?? throw new Exception("Real app does not select Unity.");
        var plan = UnityLaunchPlan.Create(args[0], directive);
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(plan.PackageRoot, "Alekrythae.App", "manifest.json")));
        var runtime = manifest.RootElement.GetProperty("runtime");
        Assert(runtime.GetProperty("engine").GetString() == "unity" && runtime.GetProperty("player").GetString() == directive.Player,
            "Generated header differs from its maintained settings.");
        Assert(runtime.GetProperty("arguments").EnumerateArray().Select(value => value.GetString()).SequenceEqual(directive.Arguments),
            "Generated arguments differ from maintained settings.");
    });
    Console.WriteLine($"{passed}/{passed} runtime policy groups passed.");
}
finally
{
    string allowed = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    if (!Path.GetFullPath(root).StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new Exception("Unsafe test cleanup.");
    Directory.Delete(root, true);
}
