using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ImmersiveRaidTime
{
    /// <summary>
    /// 语言文件的数据结构。
    ///
    /// ⚠ 5.0 起从 Newtonsoft.Json 换成 System.Text.Json：
    ///   interop 里的 Newtonsoft.Json.dll 只是**代理壳** —— 它的泛型反序列化
    ///   （DeserializeObject&lt;T&gt;）要求 T 的实例化已被 AOT 生成，而 LocaleData
    ///   是本模组的自定义类型，游戏侧不可能用到，调用它是进程级崩溃、catch 不住。
    ///   而 System.Text.Json 是 net6.0 自带的托管实现，不受此限。
    /// </summary>
    public class LocaleData
    {
        [JsonPropertyName("Language")]
        public string Language { get; set; }

        [JsonPropertyName("Translate")]
        public Dictionary<string, string> Translate { get; set; }
    }
}
