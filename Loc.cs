using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Dalamud.Interface.ImGuiNotification;
using Newtonsoft.Json;
using SimpleTweaksPlugin.Utility;

namespace SimpleTweaksPlugin;

public class LocalizedString {
    [JsonProperty("message")] public string Message { get; set; } = string.Empty;

    [JsonProperty("description")] public string Description { get; set; } = string.Empty;
}

internal static class Loc {
    private static SortedDictionary<string, LocalizedString> _localizationStrings = new();
    private static string currentLanguage = "en";

    internal static void LoadLanguage(string langCode) {
        _localizationStrings = langCode is "en" or "DEBUG"
            ? new()
            : TranslationFiles.Load(Service.PluginInterface.GetPluginLocDirectory(), langCode);
        currentLanguage = langCode;
    }

    internal static string Localize(string key, string fallbackValue, string? description = null) {
        if (currentLanguage == "DEBUG") return $"#{key}#";
        try {
            return _localizationStrings[key].Message;
        } catch {

            _localizationStrings[key] = new LocalizedString() {
                Message = fallbackValue,
                Description = description ?? $"{key} - {fallbackValue}"
            };
            return fallbackValue;
        }
    }

    internal static string ExportLoadedDictionary() {
        return JsonConvert.SerializeObject(_localizationStrings, Formatting.Indented);
    }

    internal static void ImportDictionary(string json) {
        try {
            _localizationStrings = JsonConvert.DeserializeObject<SortedDictionary<string, LocalizedString>>(json) ?? [];
        } catch {
            //
        }
    }

    public static void ClearCache() => LoadLanguage(currentLanguage);

    private class CrowdinManifest {
        [JsonProperty("languages")] public string[] Languages = [];
    }

    public static void UpdateTranslations(bool force, bool refreshLanguages = false) {
        if (LoadingTranslations) return;
        var plugin = SimpleTweaksPlugin.Plugin;
        var config = plugin.PluginConfig;
        var language = config.Language;
        var root = Service.PluginInterface.GetPluginLocDirectory();
        var interval = TimeSpan.FromHours(1);
        var updateList = refreshLanguages && (force || DateTime.Now - config.LanguageListUpdate > interval);
        var updateFile = language is not ("en" or "DEBUG") &&
                         (force || DateTime.Now - config.LanguageUpdates.GetValueOrDefault(language) > interval ||
                          !File.Exists(TranslationFiles.CachePath(root, language)));

        DownloadError = null;
        if (!updateFile && !updateList) return;
        Service.NotificationManager.AddNotification(new Notification {
            Content = updateFile ? $"Updating Language: {language}" : "Updating Language List",
            Minimized = true, InitialDuration = TimeSpan.FromSeconds(4)
        });

        LoadingTranslations = true;
        Task.Run(async () => {
            try {
                if (updateFile) {
                    await TranslationFiles.DownloadAsync(Common.HttpClient, root, language);
                    await Service.Framework.RunOnTick(() => {
                        config.LanguageUpdates[language] = DateTime.Now;
                        if (config.Language == language) plugin.SetupLocalization();
                    });
                }
            } catch (Exception ex) {
                DownloadError = ex;
                SimpleLog.Error(ex);
            }

            // A failed language list refresh must not prevent installing the Chinese package.
            try {
                if (updateList) {
                    var json = await Common.HttpClient.GetStringAsync($"{TranslationFiles.Crowdin}/manifest.json");
                    var manifest = JsonConvert.DeserializeObject<CrowdinManifest>(json);
                    if (manifest?.Languages is not { Length: > 0 } languages)
                        throw new InvalidDataException("Empty Crowdin language list.");
                    await Service.Framework.RunOnTick(() => {
                        foreach (var code in languages) config.LanguageUpdates.TryAdd(code, DateTime.MinValue);
                        config.LanguageListUpdate = DateTime.Now;
                    });
                }
            } catch (Exception ex) {
                SimpleLog.Error(ex);
                if (language != TranslationFiles.Chinese) DownloadError ??= ex;
            } finally {
                LoadingTranslations = false;
            }
        });
    }

    public static bool LoadingTranslations { get; private set; }
    public static Exception? DownloadError { get; private set; }
}
