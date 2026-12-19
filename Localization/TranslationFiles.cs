using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace SimpleTweaksPlugin;

internal static class TranslationFiles {
    internal const string Chinese = "zh-CN";
    internal const string Crowdin = "https://distributions.crowdin.net/a20076cbde84bba34152668i8hw";
    private const string ChinesePackage = "https://s3.ffxiv.wang/xlassets/pluginfiles/SimpleTweaks.zip";
    private const int MaxBytes = 2 * 1024 * 1024;

    internal static string? CachePath(string? root, string language) {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrEmpty(language) ||
            language.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')) return null;
        return Path.Combine(root, language, "strings.json");
    }

    internal static SortedDictionary<string, LocalizedString> Load(string? root, string language) {
        var strings = new SortedDictionary<string, LocalizedString>();
        if (language == Chinese) {
            using var stream = typeof(TranslationFiles).Assembly.GetManifestResourceStream("SimpleTweaksPlugin.Localization.zh-CN.json")
                ?? throw new InvalidDataException("Missing embedded zh-CN dictionary.");
            using var reader = new StreamReader(stream);
            strings = Parse(reader.ReadToEnd());
        }

        try {
            var path = CachePath(root, language);
            if (File.Exists(path)) {
                // Older caches may have only a subset of the keys in this plugin version.
                var cached = Parse(File.ReadAllText(path), allowIncomplete: true);
                foreach (var (key, value) in cached) {
                    if (!string.IsNullOrWhiteSpace(value?.Message)) strings[key] = value;
                }
            }
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) {
            SimpleLog.Warning($"Ignoring unreadable {language} translation cache: {ex.Message}");
        }

        return strings;
    }

    private static SortedDictionary<string, LocalizedString> Parse(string json, bool allowIncomplete = false) {
        var strings = JsonConvert.DeserializeObject<SortedDictionary<string, LocalizedString>>(json);
        if (strings == null || strings.Count == 0 || strings.Keys.Any(string.IsNullOrWhiteSpace) ||
            (!allowIncomplete && strings.Values.Any(value => string.IsNullOrWhiteSpace(value?.Message))))
            throw new InvalidDataException("Invalid or empty translation dictionary.");
        return strings;
    }

    internal static async Task DownloadAsync(HttpClient client, string root, string language) {
        var path = CachePath(root, language) ?? throw new InvalidDataException("Invalid translation directory or language code.");
        var json = language == Chinese
            ? await DownloadChineseAsync(client)
            : await client.GetStringAsync($"{Crowdin}/content/{language}/strings.json");

        // Validate before replacing the last working cache, even when the server returns HTTP 200.
        Parse(json, allowIncomplete: language != Chinese);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try {
            await File.WriteAllTextAsync(temporary, json);
            File.Move(temporary, path, overwrite: true);
        } finally {
            File.Delete(temporary);
        }
    }

    private static async Task<string> DownloadChineseAsync(HttpClient client) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var response = await client.GetAsync(ChinesePackage, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(MaxBytes, timeout.Token);
        using var archive = new ZipArchive(await response.Content.ReadAsStreamAsync(), ZipArchiveMode.Read);
        var entry = archive.GetEntry("zh-CN/strings.json");
        if (entry == null || entry.Length is <= 0 or > MaxBytes)
            throw new InvalidDataException("Missing or invalid zh-CN/strings.json in SimpleTweaks.zip.");

        using var file = entry.Open();
        var bytes = new byte[entry.Length];
        await file.ReadExactlyAsync(bytes);
        return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
    }
}
