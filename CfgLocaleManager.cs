using BepInEx.Configuration;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ImmersiveRaidTime
{
    public static class CfgLocaleManager
    {
        public static ConfigEntry<string> CurrentLanguage;

        private static readonly Dictionary<string, Dictionary<string, string>> _loadedTranslations = new Dictionary<string, Dictionary<string, string>>();
        private const string FallbackLangName = "English";

        /// <summary>
        /// ⚠ 必须开大小写不敏感。
        ///   Newtonsoft（4.1 用的）默认就大小写不敏感，System.Text.Json **默认区分**。
        ///   直接替换而不加这一项，语言文件的键一旦大小写对不上就会全部读不到，
        ///   且不抛异常 —— 表现为"语言选项下拉框是空的"。
        /// </summary>
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNameCaseInsensitive = true,
        };

        public static void Initialize(ConfigFile config)
        {
            string dirPath = Path.Combine(PluginsCore.pluginDir, "locales");

            _loadedTranslations.Clear();
            List<string> availableLanguages = new List<string>();

            // ⚠ 目录守卫：插件目录下没有 locales 时，Directory.GetFiles 会直接抛异常，
            //   整个插件加载就此中断。必须判存在。
            if (Directory.Exists(dirPath))
            {
                string[] jsonFiles = Directory.GetFiles(dirPath, "*.json");
                foreach (string file in jsonFiles)
                {
                    try
                    {
                        string json = File.ReadAllText(file);
                        LocaleData data = JsonSerializer.Deserialize<LocaleData>(json, JsonOpts);

                        if (data != null && !string.IsNullOrEmpty(data.Language) && data.Translate != null)
                        {
                            _loadedTranslations[data.Language] = data.Translate;
                            availableLanguages.Add(data.Language);
                        }
                    }
                    catch (Exception e)
                    {
                        // 原来是 Console.WriteLine —— 在 BepInEx IL2CPP 下是黑洞，看不到
                        PluginsCore.LogError($"[沉浸时间] 语言文件 {file} 加载失败: {e.Message}");
                    }
                }
            }
            else
            {
                PluginsCore.LogError($"[沉浸时间] 语言目录不存在，跳过加载: {dirPath}");
            }

            if (availableLanguages.Count == 0)
            {
                availableLanguages.Add(FallbackLangName);
                _loadedTranslations[FallbackLangName] = new Dictionary<string, string>();
            }

            // 绑定 Config
            CurrentLanguage = config.Bind(
                "Language / 语言",
                "Menu Language / 配置菜单语言",
                availableLanguages.Contains(FallbackLangName) ? FallbackLangName : availableLanguages[0],
                new ConfigDescription(
                    "Change Configuration menu's language (Requires game restart). / 更改 F12 配置菜单的显示语言（需要重启游戏生效）。",
                    new AcceptableValueList<string>(availableLanguages.ToArray())
                ));
        }

        public static string Get(string key)
        {
            if (_loadedTranslations.TryGetValue(CurrentLanguage.Value, out var currentDict))
            {
                if (currentDict.TryGetValue(key, out var text)) return text;
            }

            if (_loadedTranslations.TryGetValue(FallbackLangName, out var fallbackDict))
            {
                if (fallbackDict.TryGetValue(key, out var fallbackText)) return fallbackText;
            }

            return key;
        }
    }
}
