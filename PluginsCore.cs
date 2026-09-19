using BepInEx;
using BepInEx.Unity.IL2CPP;
using EFT;
using HarmonyLib;
using System;
using System.IO;
using System.Reflection;

namespace ImmersiveRaidTime
{
    /// <summary>
    /// 沉浸式战局时间 —— SPT 5.0 (BepInEx 6 / Unity IL2CPP) 移植版。
    ///
    /// 与 4.1 (Mono) 的架构差异：
    ///   · BaseUnityPlugin → BasePlugin，入口 Awake() → Load()
    ///     **BasePlugin 不是 MonoBehaviour** —— 原版那几个空的 Start/Update/OnGUI
    ///     在 5.0 里根本不会被调用，已删除。
    ///   · harmony.PatchAll()（无参扫全程序集）→ 显式列表 + 逐个 try/catch。
    ///     PatchAll 遇到任一解析不到的目标就整体抛出，会让**全部补丁静默失效**。
    ///   · Console.WriteLine → BepInEx 日志。前者在 IL2CPP 下是黑洞，
    ///     日志里一个字都看不到（原版 ShowError 就是用它，等于报错无声）。
    /// </summary>
    [BepInPlugin(PluginsInfo.GUID, PluginsInfo.NAME, PluginsInfo.VERSION)]
    [BepInProcess("EscapeFromTarkov.exe")]
    public class PluginsCore : BasePlugin
    {
        public static Player CorrectPlayer { get; set; }
        public static string CorrectGroupId { get; set; }
        public static GameWorld CorrectGameWorld { get; set; }

        public static string dllPath = Assembly.GetExecutingAssembly().Location;
        public static string pluginDir = Path.GetDirectoryName(dllPath);

        private static PluginsCore _instance;

        internal static void LogInfo(string msg)
        {
            try { _instance?.Log?.LogInfo(msg); } catch { }
        }

        internal static void LogError(string msg)
        {
            try { _instance?.Log?.LogError(msg); } catch { }
        }

        /// <summary>
        /// 所有游戏侧补丁。用显式列表而非 harmony.PatchAll()：
        /// PatchAll 一旦遇到任一无法解析的目标就会整体抛出，导致全部补丁都不生效。
        /// 逐个注册可以让单个目标失效只影响它自己。
        ///
        /// ⚠ 新增补丁必须加到这里。
        /// </summary>
        private static readonly Type[] PatchTypes =
        {
            typeof(RaidTimeManager.LocationConditionsPanel_ShowTime_Patch),
            typeof(RaidTimeManager.LocationConditionsPanel_Set_Patch),
            typeof(RaidTimeManager.TimerPanel_SetTimerText_Patch),
            typeof(RaidTimeManager.GameWorld_OnGameStarted_Patch),
            typeof(RaidTimeManager.LocalGame_InitTime_Patch),
            typeof(RaidTimeManager.LocationTimeUIPanel_ShowTime_Patch),
            typeof(RaidTimeManager.LocationTimeUIPanel_Initialize_Patch),
            typeof(GameStartPatch),
        };

        public override void Load()
        {
            _instance = this;
            Log.LogInfo($"[沉浸时间] {PluginsInfo.VERSION} 正在加载...");

            CfgLocaleManager.Initialize(Config);
            CfgManager.Initialize(Config);

            InitializePatches();

            Log.LogInfo("[沉浸时间] 加载完成");
        }

        private void InitializePatches()
        {
            var harmony = new Harmony(PluginsInfo.GUID);
            int ok = 0, fail = 0;

            foreach (Type patchType in PatchTypes)
            {
                try
                {
                    harmony.PatchAll(patchType);
                    ok++;
                    Log.LogInfo($"[沉浸时间] 补丁成功: {patchType.Name}");
                }
                catch (Exception ex)
                {
                    fail++;
                    // 失败不致命，但必须吵出来 —— 静默失效是这类移植最难查的问题
                    Log.LogError($"[沉浸时间] 补丁失败 {patchType.Name}: {ex.Message}");
                }
            }

            Log.LogInfo($"[沉浸时间] 补丁注册完成: 成功 {ok}, 失败 {fail}");
        }
    }

    /// <summary>游戏启动 Patch，用于捕获关键实例。</summary>
    [HarmonyPatch]
    public class GameStartPatch
    {
        private static MethodBase TargetMethod()
        {
            var m = AccessTools.Method(typeof(GameWorld), "OnGameStarted");
            if (m == null) throw new MissingMethodException("GameWorld.OnGameStarted 未找到");
            return m;
        }

        [HarmonyPostfix]
        public static void Postfix(GameWorld __instance)
        {
            try
            {
                if (__instance == null) return;
                PluginsCore.CorrectGameWorld = __instance;
                PluginsCore.CorrectPlayer = __instance.MainPlayer;
                PluginsCore.CorrectGroupId = __instance.MainPlayer?.Profile?.Info?.GroupId ?? "";
            }
            catch (Exception ex)
            {
                PluginsCore.LogError($"[沉浸时间] 战局启动处理异常: {ex}");
            }
        }
    }
}
