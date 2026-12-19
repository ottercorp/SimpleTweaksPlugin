#:property PublishAot=false
using System.Collections;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;

// Exercise the actual plugin DLL and package without a running game or network access.
var bin = Path.GetFullPath($"bin/{args[0]}");
var dalamud = Environment.GetEnvironmentVariable("DALAMUD_HOME")!;
AssemblyLoadContext.Default.Resolving += (ctx, name) => {
    var path = Path.Combine(dalamud, name.Name + ".dll");
    return File.Exists(path) ? ctx.LoadFromAssemblyPath(path) : null;
};
var plugin = Assembly.LoadFrom(Path.Combine(bin, "SimpleTweaksPlugin.dll"));
var files = plugin.GetType("SimpleTweaksPlugin.TranslationFiles", true)!;
const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
var download = files.GetMethod("DownloadAsync", flags)!.CreateDelegate<Func<HttpClient, string, string, Task>>();
var load = files.GetMethod("Load", flags)!.CreateDelegate<Func<string, string, IDictionary>>();
var folder = Directory.CreateTempSubdirectory();
var cache = Path.Combine(folder.FullName, "zh-CN", "strings.json");

void Check(bool ok, string description) {
    if (!ok) throw new Exception(description);
}

byte[] Zip(string path, string text) {
    using var data = new MemoryStream();
    using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true)) {
        using var output = zip.CreateEntry(path).Open();
        output.Write(Encoding.UTF8.GetBytes(text));
    }
    return data.ToArray();
}

try {
    var source = File.ReadAllBytes("Localization/zh-CN.json");
    using var resource = plugin.GetManifestResourceStream("SimpleTweaksPlugin.Localization.zh-CN.json")!;
    using var embedded = new MemoryStream();
    resource.CopyTo(embedded);
    Check(embedded.ToArray().SequenceEqual(source), "Embedded dictionary differs from source");
    var baseline = load(folder.FullName, "zh-CN");
    Check(baseline.Contains("ImprovedWorldVisit / Native"), "Missing offline translations");

    var handler = new ResponseHandler();
    using var client = new HttpClient(handler);
    handler.Body = File.ReadAllBytes(args[1]);
    await download(client, folder.FullName, "zh-CN");
    Check(handler.Url == "https://s3.ffxiv.wang/xlassets/pluginfiles/SimpleTweaks.zip", "Incorrect Chinese URL");
    Check(File.ReadAllBytes(cache).SequenceEqual(source), "Downloaded dictionary differs from source");

    const string partial = """{"All Tweaks":{"message":"override"}}""";
    handler.Body = Zip("zh-CN/strings.json", partial);
    await download(client, folder.FullName, "zh-CN");
    var merged = load(folder.FullName, "zh-CN");
    var entry = merged["All Tweaks"]!;
    Check(merged.Count == baseline.Count && (string)entry.GetType().GetProperty("Message")!.GetValue(entry)! == "override",
        "Cache overrides or fallback keys were lost");

    foreach (var invalid in new[] {
        "not a zip"u8.ToArray(),
        Zip("../strings.json", partial),
        Zip("zh-CN/strings.json", "{}"),
        Zip("zh-CN/strings.json", new string('x', 2 * 1024 * 1024 + 1))
    }) {
        handler.Body = invalid;
        try {
            await download(client, folder.FullName, "zh-CN");
            throw new Exception("Accepted invalid language pack");
        } catch (InvalidDataException) { }
        Check(File.ReadAllText(cache) == partial, "Bad download overwrote a valid cache");
    }

    handler.Status = System.Net.HttpStatusCode.Forbidden;
    try {
        await download(client, folder.FullName, "zh-CN");
        throw new Exception("HTTP 403 was treated as a success");
    } catch (HttpRequestException) { }
    Check(File.ReadAllText(cache) == partial, "HTTP error overwrote a valid cache");
    handler.Status = System.Net.HttpStatusCode.OK;

    File.WriteAllText(cache, "{");
    Check(load(folder.FullName, "zh-CN").Count == baseline.Count, "Corrupt cache suppressed the embedded dictionary");
    handler.Body = Encoding.UTF8.GetBytes(partial);
    await download(client, folder.FullName, "fr");
    Check(handler.Url.StartsWith("https://distributions.crowdin.net/") && handler.Url.EndsWith("/content/fr/strings.json")
        && load(folder.FullName, "fr").Count == 1, "Crowdin languages must stay separate");
    Console.WriteLine($"Verified {baseline.Count} embedded translations, S3 package, cache fallback and Crowdin routing");
} finally {
    folder.Delete(true);
}

sealed class ResponseHandler : HttpMessageHandler {
    public System.Net.HttpStatusCode Status = System.Net.HttpStatusCode.OK;
    public byte[] Body = [];
    public string Url = "";
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
        Url = request.RequestUri!.AbsoluteUri;
        return Task.FromResult(new HttpResponseMessage(Status) { Content = new ByteArrayContent(Body) });
    }
}
