using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.UI;
using EFT.UI.BattleTimer;
using EFT.UI.Matchmaker;
using EFT.Weather;
using HarmonyLib;
using JsonType;
using System;
using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;

namespace ImmersiveRaidTime
{
    public class RaidTimeManager
    {
        //判断选择的时间点
        public static bool IsInvertedTime = false;
        //缓存战局时间
        private static TimeSpan? _tempRaidSessionTime;   // 原战局时长（用于恢复）
        private static DateTime? _pauseTime;

        // ==================== 托管 ↔ IL2CPP 时间类型桥 ====================
        //
        // ⚠ System.DateTime / System.TimeSpan 与 Il2CppSystem.DateTime / TimeSpan
        //   是**完全不同的类型**，彼此不能隐式互换。而 Harmony 是按签名匹配补丁的 ——
        //   参数类型写错不会报错，只会静默失配（本项目在 DateTime/TimeSpan 上栽过：
        //   照抄 4.1 的 System 版本签名，补丁挂上了却一次都不触发）。
        //
        //   两者都是 struct 且都有 Ticks，所以互转只需要走 Ticks。
        //   策略：**所有时间算术都留在托管的 System.* 上做**
        //   （构造、比较、格式化用起来更顺手），只在读写游戏的两端各转一次。
        private static Il2CppSystem.DateTime ToIl2Cpp(DateTime dt) => new Il2CppSystem.DateTime(dt.Ticks, Il2CppSystem.DateTimeKind.Utc);
        private static DateTime ToManaged(Il2CppSystem.DateTime dt) => new DateTime(dt.Ticks, DateTimeKind.Utc);
        private static Il2CppSystem.TimeSpan ToIl2Cpp(TimeSpan ts) => new Il2CppSystem.TimeSpan(ts.Ticks);
        private static TimeSpan ToManaged(Il2CppSystem.TimeSpan ts) => new TimeSpan(ts.Ticks);

        // ⚠ Il2CppSystem.Nullable<T> 虽然名字叫 Nullable，在这里是**引用类型**：
        //   它的实例本身可能为 null，取 Value 前必须先判引用非空再判 HasValue，
        //   直接读 .Value 在无值时抛异常。
        private static bool TryGet(Il2CppSystem.Nullable<Il2CppSystem.DateTime> n, out DateTime value)
        {
            value = default;
            if (n == null || !n.HasValue) return false;
            value = ToManaged(n.Value);
            return true;
        }

        private static bool TryGet(Il2CppSystem.Nullable<Il2CppSystem.TimeSpan> n, out TimeSpan value)
        {
            value = default;
            if (n == null || !n.HasValue) return false;
            value = ToManaged(n.Value);
            return true;
        }

        /// <summary>
        /// 发通知。
        ///
        /// ⚠ 5.0 的 DisplayMessageNotification 是 5 参，比 4.1 多了 `rawText`；
        ///   而且颜色参数是 **Il2CppSystem.Nullable&lt;Color&gt;** —— 它是引用类型，
        ///   传 null 能编译，运行时会在原生侧空指针崩溃（值类型参数的封送存根走
        ///   ToPtrNotNull，不接受空指针，本项目已实测）。必须 new 出真实实例。
        /// </summary>
        private static void Notify(string msg, ENotificationIconType icon = ENotificationIconType.Default)
        {
            try
            {
                NotificationManager.DisplayMessageNotification(
                    msg,
                    ENotificationDurationType.Default,
                    icon,
                    new Il2CppSystem.Nullable<Color>(Color.white),
                    false);
            }
            catch (Exception err) { ShowError(err); }
        }

        //处理时间的工具方法（全部是纯托管算术，不受 IL2CPP 影响）
        public static class TimeHelper
        {
            public static DateTime GetUTCTime() => DateTime.UtcNow;
            public static DateTime GetRealTime() => GetUTCTime().AddHours(CfgManager.UtcOffset.Value).AddHours(CfgManager.UseDaylightSaving.Value ? 1 : 0);
            public static DateTime GetDateTime() => GetRealTime().AddHours(IsInvertedTime ? 12 : 0);
            public static string GetDayTimeString() => GetRealTime().ToString("HH:mm:ss");
            public static string GetNightTimeString() => GetRealTime().AddHours(12).ToString("HH:mm:ss");
            public static DateTime GetTarkovTime() => DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 7).UtcDateTime.AddHours(3).AddHours(IsInvertedTime ? 12 : 0);
            public static bool IsDayTime() => GetDateTime().Hour >= 8 && GetDateTime().Hour < 20;
        }

        //处理日志的工具方法
        public static void ShowError(Exception err)
        {
            // ⚠ 原实现是 Console.WriteLine —— 在 BepInEx 6 / IL2CPP 下那是**黑洞**，
            //   日志里一个字都看不到。也就是说 4.1 版所有异常都是无声的。
            PluginsCore.LogError($"[沉浸时间] {err.Message}\n{err.StackTrace}");
        }

        //立刻刷新一次时间
        public static void ApplyDynamicTimeChange()
        {
            if (PluginsCore.CorrectGameWorld == null || PluginsCore.CorrectGameWorld.GameDateTime == null) return;

            // 工厂 / 藏身处是全室内封闭场景，没有可用天气，改天色没有意义。
            // 原实现用 GameObject.Find("Weather") 判断；5.0 改用 WeatherController.Instance：
            //   它是单例，生命周期可靠（Awake 挂上自己、OnDestroy 清空），
            //   而且它是 UnityEngine.Object —— 对象销毁后 Unity 的 == 重载仍能让判空成立。
            if (WeatherController.Instance == null) return;

            try
            {
                DateTime targetTime = TimeHelper.GetDateTime();

                if (CfgManager.EnableRaidTimeChanger.Value)
                {
                    // ⚠ force:true 不可省 —— 天气事件期间 GameDateTime 会被 Lock()，
                    //   不加 force 时 Reset 会**静默返回**，表现为"设置点了没反应"。
                    PluginsCore.CorrectGameWorld.GameDateTime.Reset(ToIl2Cpp(targetTime), ToIl2Cpp(targetTime), 1f, true);
                    Notify("战局时间流速已同步现实速度。");
                }
                else
                {
                    PluginsCore.CorrectGameWorld.GameDateTime.Reset(ToIl2Cpp(TimeHelper.GetUTCTime()), ToIl2Cpp(TimeHelper.GetTarkovTime()), 7f, true);
                    Notify("战局时间流速已恢复游戏速度。");
                }
            }
            catch (Exception err)
            {
                ShowError(err);
            }
        }

        //启用无限战局时间
        public static void ApplyInfiniteRaidTime(bool isInitialLoad = false)
        {
            if (!Singleton<AbstractGame>.Instantiated) return;
            var gameInstance = Singleton<AbstractGame>.Instance;
            if (gameInstance == null || gameInstance.GameTimer == null) return;

            try
            {
                var timer = gameInstance.GameTimer;

                if (CfgManager.EnableRaidTimeChanger.Value && CfgManager.ImmersiveInfiniteRaid.Value)
                {
                    //缓存当前战局时长（SessionTime），用于恢复
                    if (_tempRaidSessionTime == null && TryGet(timer.SessionTime, out var sessionTime))
                    {
                        _tempRaidSessionTime = sessionTime;
                    }

                    //记录暂停的瞬间（切换到伪无限时长相当于暂停了原有的战局计时器）
                    _pauseTime = DateTime.UtcNow;

                    //把真正的战局时长（SessionTime）拉长到 2200-01-01。
                    //注意：MIA/迷失的判定依据是 SessionTime（见 EndByTimerScenario），
                    //只改 _escapeDateTime 只影响 UI 显示，这里必须改 SessionTime 才能真正禁用迷失。
                    //彩蛋：我们的征途是星辰大海，直到 2200 年 1 月 1 日！
                    DateTime endDate = new DateTime(2200, 1, 1);
                    DateTime start = TryGet(timer.StartDateTime, out var st) ? st : DateTime.UtcNow;
                    TimeSpan infiniteDuration = endDate - start;

                    // ChangeSessionTime 内部会自动把 _escapeDateTime 同步为
                    // StartDateTime + SessionTime，并触发 SessionTimeChanged 事件更新计时器面板，
                    // 所以不需要（在 5.0 也没法）再手动去改那个字段。
                    timer.ChangeSessionTime(ToIl2Cpp(infiniteDuration));
                }
                else
                {
                    //从缓存恢复时间
                    if (_tempRaidSessionTime == null) return;
                    _pauseTime ??= DateTime.UtcNow;

                    //计算从暂停到现在过去了多久，把战局整体时间段向后推迟
                    TimeSpan totalPauseTime = DateTime.UtcNow - _pauseTime.Value;
                    timer.ChangeSessionTime(ToIl2Cpp(_tempRaidSessionTime.Value + totalPauseTime));

                    _tempRaidSessionTime = null;
                    _pauseTime = null;
                }
            }
            catch (Exception err)
            {
                ShowError(err);
            }
        }

        //让选图界面显示真实时间的Patch
        [HarmonyPatch(typeof(LocationConditionsPanel), nameof(LocationConditionsPanel.UpdateConditions))]
        public static class LocationConditionsPanel_ShowTime_Patch
        {
            [HarmonyPostfix]
            private static void Postfix(LocationConditionsPanel __instance)
            {
                if (__instance == null || !CfgManager.EnableRaidTimeChanger.Value) return;
                try
                {
                    // ⚠ 5.0 起这些字段都是 interop 生成的**同名公开属性**。
                    //   4.1 用 AccessTools.Field 反射读私有字段 —— 那在 IL2CPP 下只会拿到 null
                    //   （反射操作的是托管代理对象，与原生内存无关），整段逻辑会静默失效。
                    TextMeshProUGUI currentTime = __instance._currentPhaseTime;
                    TextMeshProUGUI inverseTime = __instance._nextPhaseTime;
                    if (currentTime == null) return;

                    bool isChoosingMap = __instance._takeFromCurrent;
                    bool isNotFactory = __instance._needTimerUpdate;
                    EDateTime selectedTimePhase = __instance.SelectedDateTime;

                    if (!isNotFactory) return;   // 工厂地图本来就不显示

                    if (isChoosingMap)
                    {
                        //在选图界面
                        currentTime.SetMonospaceText(TimeHelper.GetDayTimeString(), true);
                        //神秘，这里还真得分开写，夜晚时钟可能被顺手扬了
                        if (inverseTime != null) inverseTime.SetMonospaceText(TimeHelper.GetNightTimeString(), true);
                    }
                    else
                    {
                        //二级准备页面：根据选择的时间设置真实时间并更新面板
                        string time = (selectedTimePhase == EDateTime.PAST) ? TimeHelper.GetNightTimeString() : TimeHelper.GetDayTimeString();
                        currentTime.SetMonospaceText(time, true);
                    }
                }
                catch (Exception err)
                {
                    ShowError(err);
                }
            }
        }

        //捕获玩家选择白图还是夜图的Patch
        [HarmonyPatch]
        public static class LocationConditionsPanel_Set_Patch
        {
            /// <summary>
            /// ⚠ 5.0 的 LocationConditionsPanel.Set 有**两个重载**（3 参与 4 参），
            ///   都带 RaidSettings 参数。原来写 `[HarmonyPatch(typeof(X), nameof(X.Set))]`
            ///   会因为重载歧义而解析失败。
            ///   而且只挂其中一个会漏掉另一条调用路径 —— 本项目在 ClearPrepareScreen 上
            ///   正是被"只挂了一个重载"咬过（补丁显示成功，实际从不触发）。
            ///   所以这里把带 RaidSettings 的重载全部挂上。
            /// </summary>
            private static IEnumerable<MethodBase> TargetMethods()
            {
                var found = new List<MethodBase>();
                foreach (var m in AccessTools.GetDeclaredMethods(typeof(LocationConditionsPanel)))
                {
                    if (m.Name != "Set") continue;

                    bool hasRaidSettings = false;
                    foreach (var p in m.GetParameters())
                    {
                        if (p.ParameterType == typeof(RaidSettings)) { hasRaidSettings = true; break; }
                    }
                    if (hasRaidSettings) found.Add(m);
                }

                // 绝不静默 —— 返回空集合会让 PatchAll 通过而实际零效果
                if (found.Count == 0)
                    throw new MissingMethodException("LocationConditionsPanel.Set(RaidSettings) 未找到");

                return found;
            }

            [HarmonyPostfix]
            private static void Postfix(LocationConditionsPanel __instance, RaidSettings raidSettings)
            {
                try
                {
                    if (__instance == null || raidSettings?.SelectedLocation == null || !CfgManager.EnableRaidTimeChanger.Value) return;

                    // Factory 不做昼夜切换，直接不管
                    if (!raidSettings.SelectedLocation.Id.ToLower().Contains("factory"))
                    {
                        //从 raidSettings 直接捕获时间选择器
                        IsInvertedTime = raidSettings.SelectedDateTime != EDateTime.CURR;
                    }
                }
                catch (Exception err)
                {
                    ShowError(err);
                }
            }
        }

        //修改战局计时器显示的Patch
        [HarmonyPatch(typeof(TimerPanel), nameof(TimerPanel.SetTimerText))]
        public class TimerPanel_SetTimerText_Patch
        {
            [HarmonyPrefix]
            private static void Prefix(TimerPanel __instance, ref Il2CppSystem.TimeSpan timeSpan)
            {
                if (!(CfgManager.EnableRaidTimeChanger.Value && CfgManager.ImmersiveInfiniteRaid.Value)) return;

                //我们只修改战局主计时器，而不修改其它的计时器面板。
                // ⚠ 用 TryCast 而不是 is —— interop 代理按声明类型包装，is 判定不可靠。
                if (__instance.TryCast<MainTimerPanel>() == null) return;

                timeSpan = ToIl2Cpp(TimeHelper.GetDateTime().TimeOfDay);
            }
        }

        //在开始游戏时刷新时间设置的Patch
        [HarmonyPatch]
        public class GameWorld_OnGameStarted_Patch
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
                    //初始化沉浸战局
                    ApplyInfiniteRaidTime(true);
                }
                catch (Exception err)
                {
                    ShowError(err);
                }
            }
        }

        //在地图加载完成前应用时间修改的Patch
        [HarmonyPatch]
        public static class LocalGame_InitTime_Patch
        {
            private static MethodBase TargetMethod()
            {
                var m = AccessTools.Method(typeof(BaseLocalGame<EftGamePlayerOwner>), "InitWeather");
                if (m == null) throw new MissingMethodException("BaseLocalGame.InitWeather 未找到");
                return m;
            }

            [HarmonyPostfix]
            private static void Postfix(BaseLocalGame<EftGamePlayerOwner> __instance)
            {
                if (!CfgManager.EnableRaidTimeChanger.Value) return;
                try
                {
                    if (__instance == null) return;

                    // 工厂排除。
                    // ⚠ 5.0 的 BaseLocalGame 没有 4.1 那个 location 字段（已用 MetaDump 核对）。
                    //   改从 _raidSettings 取 —— 注意它的类型是 **LocalRaidSettings**（不是
                    //   RaidSettings，两者没有继承关系），上面有现成的字符串字段 `location`
                    //   就是地图 id，不必再绕 selectedLocation.Id。
                    string locId = __instance._raidSettings?.location;
                    if (!string.IsNullOrEmpty(locId) && locId.ToLower().Contains("factory")) return;

                    // GameDateTime 在 5.0 是公开属性（4.1 用反射取，且要传 force）
                    GameDateTime gameDateTime = __instance.GameDateTime;
                    if (gameDateTime == null) return;

                    DateTime targetTime = TimeHelper.GetDateTime();
                    // force:true —— 见 ApplyDynamicTimeChange 里的说明
                    gameDateTime.Reset(ToIl2Cpp(targetTime), ToIl2Cpp(targetTime), 1f, true);
                }
                catch (Exception err)
                {
                    ShowError(err);
                }
            }
        }

        //修改单击O键的QOL时间显示结果的Patch
        [HarmonyPatch(typeof(LocationTimeUIPanel), nameof(LocationTimeUIPanel.ShowTimeWithIcon))]
        public class LocationTimeUIPanel_ShowTime_Patch
        {
            [HarmonyPostfix]
            static void Postfix(LocationTimeUIPanel __instance, Il2CppSystem.DateTime timeOfDay)
            {
                try
                {
                    // ⚠ 5.0：_timePanel 是 interop 生成的公开属性，不是可反射的私有字段
                    TextMeshProUGUI timePanel = __instance._timePanel;
                    if (timePanel == null) return;

                    //获取玩家的现实时间和战局时间
                    string realTimeText = DateTime.Now.ToString("HH:mm");
                    string raidTimeText = ToManaged(timeOfDay).ToString("HH:mm");

                    //判断地图
                    bool isFactory = false;
                    if (Singleton<GameWorld>.Instantiated && !string.IsNullOrEmpty(Singleton<GameWorld>.Instance.LocationId))
                    {
                        isFactory = Singleton<GameWorld>.Instance.LocationId.ToLower().Contains("factory");
                    }

                    //默认为战局时间
                    string finalText = raidTimeText;

                    //开启沉浸战局下，这里只会显示时间图标，不会显示时间
                    //未开启沉浸战局且开启显示真实时间，则工厂会显示真实时间，其余地图会显示战局时间 | 真实时间
                    //未开启沉浸战局且未开启显示真实时间，则按照原版逻辑（工厂不显示时间，其余地图显示时间）
                    if (!CfgManager.ImmersiveInfiniteRaid.Value)
                    {
                        if (CfgManager.ShowRealTime.Value)
                        {
                            finalText = isFactory ? realTimeText : $"{raidTimeText} | {realTimeText}";
                        }
                        else
                        {
                            finalText = isFactory ? "" : raidTimeText;
                        }
                    }
                    else
                    {
                        //沉浸式战局只在启用时间同步才有效
                        if (CfgManager.EnableRaidTimeChanger.Value) finalText = "";
                    }

                    //覆盖文本
                    timePanel.SetText(finalText);
                }
                catch (Exception err)
                {
                    ShowError(err);
                }
            }
        }

        //劫持QOL时间显示的Patch
        [HarmonyPatch(typeof(LocationTimeUIPanel), nameof(LocationTimeUIPanel.Initialize))]
        public class LocationTimeUIPanel_Initialize_Patch
        {
            [HarmonyPostfix]
            static void Postfix(LocationTimeUIPanel __instance)
            {
                try
                {
                    //反射获取时间面板 —— 5.0 起直接读公开属性
                    TextMeshProUGUI timePanel = __instance._timePanel;
                    if (timePanel != null)
                    {
                        //强制显示面板
                        timePanel.gameObject.SetActive(true);
                    }
                }
                catch (Exception err)
                {
                    ShowError(err);
                }
            }
        }
    }
}
