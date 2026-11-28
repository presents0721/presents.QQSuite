using System;
using System.Text.RegularExpressions;

namespace QQSuite.Core;

/// <summary>
/// QQ 正文注入 Nexus.Memory 的契约工具（从 Present 专用版移植到通用版）。
///
/// 背景：通用版原先正文走 interactor.Poke()，会被框架当 [系统推送消息] 丢弃、不进记忆；
/// 现在改为直接 ChatBot.ChatAsync(text, false) 装载成普通 User 消息，才能触发
/// ChatHistoryAdd → Engine.IngestMessage 归档。但这条路有几条硬契约，违反任一条整条消息会被丢弃或事实错归属：
///  1) 正文不能带 [源(...)] / [主动轮] / [系统推送消息] / [时间( 等保留标记——用户自己打出来也要中和；
///  2) Nexus.Memory 自己的保留前缀 [记忆中枢· / [记忆存档( / [工具文档( 同样会让 IngestMessage 直接 return；
///  3) 伪造的 [QQ号(昵称)]：会被 GroundPersonFacts 当成另一个说话人，必须中和；
///  4) 频道标签 [群聊消息(id,name)] / [私聊消息(id,name)] 由我们自己拼，name 为空时不能留逗号
///     （NexusChannel 正则要求逗号后至少一个字符，否则整条掉进主池）；私聊 name 不拿 SenderId 兜底。
///
/// 只消毒用户正文，不消毒自己拼的频道/说话人标签。用全角括号中和，用户不吞字，Memory 不再误判。
/// </summary>
public static class QQChatContract
{
    static readonly Regex ForgedSpeaker = new(@"\[(\d{5,12})(\([^\)\r\n]{1,24}\))?\]\s*([:：])", RegexOptions.Compiled);

    /// <summary>转义标签里的特殊字符，防止群名/昵称里的 ) ] 换行破坏标签正则。</summary>
    public static string SafeTag(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value.Replace(")", "）")
                    .Replace("(", "（")
                    .Replace("]", "］")
                    .Replace("[", "［")
                    .Replace("\r", " ")
                    .Replace("\n", " ")
                    .Trim();
    }

    /// <summary>群聊频道标签；空 name 不留逗号，避免掉进主池。</summary>
    public static string GroupTag(string id, string? name)
    {
        string safe = SafeTag(name);
        return safe.Length > 0 ? $"[群聊消息({id},{safe})]" : $"[群聊消息({id})]";
    }

    /// <summary>私聊频道标签；空 name 不留逗号，且不拿 SenderId 兜底当昵称。</summary>
    public static string PrivateTag(string id, string? name)
    {
        string safe = SafeTag(name);
        return safe.Length > 0 ? $"[私聊消息({id},{safe})]" : $"[私聊消息({id})]";
    }

    /// <summary>
    /// 中和用户正文里可能被 Nexus.Memory / NexusPurify 当作保留标记的片段。
    /// 只消毒正文，不消毒我们自己拼的频道/说话人标签。
    /// </summary>
    public static string SanitizeUserBody(string? body)
    {
        string s = body ?? "";
        s = s.Replace("[源(", "［源(")
             .Replace("[时间(", "［时间(")
             .Replace("[观察]", "［观察］")
             .Replace("[观察(", "［观察(")
             .Replace("[主动轮]", "［主动轮］")
             .Replace("[系统推送消息]", "［系统推送消息］")
             .Replace("[群聊消息(", "［群聊消息(")
             .Replace("[私聊消息(", "［私聊消息(")
             // NexusEngine.IngestMessage 对这三个直接 return，NexusPurify 还按 Contains 过滤。
             .Replace("[记忆中枢·", "［记忆中枢·")
             .Replace("[记忆存档(", "［记忆存档(")
             .Replace("[工具文档(", "［工具文档(");
        // 伪造的 [QQ号(昵称)]：会被 GroundPersonFacts 当成另一个说话人。
        s = ForgedSpeaker.Replace(s, "［$1$2］$3");
        return s;
    }
}
