using System;
using System.Collections.Generic;
using System.Linq;

namespace QQSuite.Core;

/// <summary>
/// 按会话分桶的近期聊天上下文。用途：焦点从一个群切到另一个群、AI 被唤醒时，
/// 把新群最近若干条消息一起注入 Poke 文本，让 AI「跟上来」，不至于只看触发那一条就断片作答。
///
/// 设计要点：
/// - 每个群/私聊各自一个环形队列，互不稀释：A 群刷 100 条也不会挤掉 B 群的上下文。
/// - 无条件记录所有消息（含被黑白名单/焦点挡下的）——这些「错过的消息」正是切换时要补的前情。
/// - 只存内存，热重载随模块丢弃；容量固定，老的自动出队，不落盘。
/// - QChatService 的事件回调用锁兜底，避免 OneBot 接收线程与 OnUpdate 线程的跨线程隐患。
/// </summary>
public sealed class ChatContextBuffer
{
    readonly int perChat;
    readonly int limit;
    readonly int maxChars;
    readonly object gate = new();
    readonly Dictionary<string, Queue<string>> chats = new(StringComparer.Ordinal);

    public ChatContextBuffer(int perChat, int limit, int maxChars)
    {
        this.perChat = Math.Clamp(perChat, 5, 500);
        this.limit = Math.Clamp(limit, 1, this.perChat);
        this.maxChars = Math.Clamp(maxChars, 200, 20000);
    }

    public static string GroupKey(long groupId) => "群:" + groupId;
    public static string PrivateKey(long userId) => "私聊:" + userId;

    /// <summary>无条件记一条聊天消息（含被挡下的），按会话分桶。</summary>
    public void Add(string key, string line)
    {
        if (string.IsNullOrWhiteSpace(key) || line == null) return;
        lock (gate)
        {
            if (!chats.TryGetValue(key, out Queue<string>? q))
                chats[key] = q = new Queue<string>();
            q.Enqueue(line);
            while (q.Count > perChat) q.Dequeue();
        }
    }

    /// <summary>取某会话最近条数（时间正序：旧→新），按文本内容排除指定的行。</summary>
    public string[] Recent(string key, ISet<string>? excludeLines = null)
    {
        lock (gate)
        {
            if (!chats.TryGetValue(key, out Queue<string>? q) || q.Count == 0)
                return Array.Empty<string>();
            var kept = (excludeLines == null ? q.ToArray() : q.Where(x => !excludeLines.Contains(x)).ToArray());
            return kept[^Math.Min(kept.Length, limit)..];
        }
    }

    /// <summary>
    /// 渲染成可拼在 Poke 文本前的中文上下文块。为空（该会话还没有历史）返回空串。
    /// excludeLines = 当前这批即将一起发送的消息文本，按内容排除，避免和当前消息重复
    /// （PreMessageBuffer 攒的旧消息与 MessageBuffer 的新消息在缓冲里未必相邻，按位置排除会排错，故按内容）。
    /// 两端都有明确标记，AI 一眼分清历史和当前。
    /// </summary>
    public string Describe(string key, string where, ISet<string>? excludeLines = null)
    {
        string[] rows = Recent(key, excludeLines);
        if (rows.Length == 0) return "";

        string tail = "[QQ上下文结束] 以上是历史，下面才是当前需要处理的消息：";
        for (int take = Math.Min(rows.Length, limit); take >= 1; take--)
        {
            var lines = new List<string>
            {
                $"[QQ上下文] 你刚切到「{where}」，下面是这个会话最近 {take} 条（含你不在时错过的），供你跟上话题："
            };
            foreach (string r in rows[^take..]) lines.Add("  " + r);
            lines.Add(tail);
            string text = string.Join("\n", lines);
            if (text.Length <= maxChars) return text;
        }

        // 极端：连一条带说明都塞不下，退化为一行摘要，保证至少给点上下文。
        string one = rows[^1];
        return "[QQ上下文] " + (one.Length <= maxChars ? one : one[..Math.Max(0, maxChars)]);
    }

    public int ChatCount { get { lock (gate) return chats.Count; } }
}
