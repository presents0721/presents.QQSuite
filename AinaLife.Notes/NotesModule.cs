// 原项目：AinaLife.Notes 4.2.2（作者 AinaLife，https://github.com/AinaLife-ai/AinaLife.Notes）。
// 本文件是 QQ 全能套件 5.x 的移植重写版，相对原版做了这些适配与修复：
//  1. 自动纸条不再 ChatBot.ChatAsync(...)：那条路会把生成指令当用户正文进主对话/Nexus.Memory，
//     还会让 AI 顺手调用 QChat 发到最近群。改为私有 ChatHistoryAgentThread 直调语言模型。
//  2. 公开版只用官方 Interactor 自带的 Poke 通道（官方没有 Observe），与官方 QChat 的机械消息写法一致；
//     作者本机定制版另走 Observe，不在这份公开源码里使用。
//  3. 纸条正文经 QQChatContract.SanitizeUserBody() 中和保留标记，AI 之后引用纸条时不会污染记忆。
//  4. 修掉首次启用就立刻生成一张、AutoSendType=None 却照样发送、旧状态无下一轮时间等 bug。
//  5. 状态键改为 QQSuite/Notes/state（兼容旧 Notes/state），安卓端没有 System.Drawing.Common，
//     图片渲染按 ANDROID 符号裁掉并降级为文本便条，避免编译不过/运行时缺程序集。
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Alife.Foundation;
using Alife.Framework;
using Alife.Function.FunctionCaller;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel.Agents;
using Microsoft.SemanticKernel.ChatCompletion;
using QQSuite.Core;
#if !ANDROID
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
#endif

namespace AinaLife.Notes;

public class NotesConfig
{
    [DisplayName("自动·最小间隔（小时）")]
    [Description("自动温柔纸条的随机间隔下限；填 0 时按 0.5 小时计算。最小间隔为 0 且最大间隔为 0 时关闭自动纸条")]
    public double AutoIntervalMinHours { get; set; } = 2;

    [DisplayName("自动·最大间隔（小时）")]
    [Description("自动温柔纸条的随机间隔上限；填 0 表示关闭自动纸条")]
    public double AutoIntervalMaxHours { get; set; } = 5;

    [DisplayName("纸条·最多保留")]
    [Description("纸条最多保留多少张，超出后丢掉最旧的；填 0 表示不限制")]
    public int MaxNotes { get; set; } = 100;

    [DisplayName("自动纸条·发送范围")]
    [Description("all=群和私聊都发；group=只发群；private=只发私聊。手动留纸条时可以在 AddNote 里单独指定")]
    public string AutoNoteChannel { get; set; } = "all";

    [DisplayName("纸条·发送群")]
    [Description("群号列表，英文逗号分隔，例如 123,456；留空不发群。手动留纸条和自动纸条都会发到这里")]
    public string SendGroups { get; set; } = "";

    [DisplayName("纸条·发送私聊")]
    [Description("QQ 号列表，英文逗号分隔；留空不发私聊。手动留纸条和自动纸条都会发到这里")]
    public string SendPrivate { get; set; } = "";

    [DisplayName("纸条·签名")]
    [Description("便条右下角的手写签名；留空则自动使用当前角色名")]
    public string Signature { get; set; } = "";

    [DisplayName("纸条·发图片")]
    [Description("开启时用内置便条模板渲染图片；关闭时只发纯文本。便条版式由插件统一生成，AI 只写内容。安卓端缺少绘图库，固定按纯文本发送")]
    public bool SendImage { get; set; } = true;
}

public class NoteItem
{
    public string Content { get; set; } = "";
    public string Time { get; set; } = "";
    public bool IsAuto { get; set; }
    /// <summary>all=两边都发；group=只发群；private=只发私聊。旧状态缺字段时按 all 处理。</summary>
    public string Channel { get; set; } = "all";
}

public class NotesState
{
    public List<NoteItem> Notes { get; set; } = new();
    public DateTime LastAutoTime { get; set; }
    public DateTime NextAutoTime { get; set; }
}

/// <summary>
/// 温柔纸条：留 / 看 / 删 / 清空，以及按随机间隔由 AI 自主生成暖心话。
/// 作为「QQ 全能套件」第 15 个功能卡片接入，由总控按开关动态创建/销毁。
/// 不加 [Module]：套件内功能都是普通类，避免模块列表里多出一个可单独勾选的重复项。
/// </summary>
public class NotesModule(
    XmlFunctionCaller functionCaller,
    ILogger<NotesModule> logger,
    Interactor<NotesModule> interactor,
    StorageSystem storageSystem,
    QChatService qChatService
) : ChatBehaviour, IConfigurable<NotesConfig>
{
    public NotesConfig Configuration { get; set; } = null!;

    const string StatePath = "QQSuite/Notes/state";
    const string LegacyStatePath = "Notes/state";
    const int MaxContentLength = 200;

    int generating;
    readonly object stateGate = new();
    NotesState State { get; set; } = new();

    /// <summary>签名为空时自动用当前角色名，避免把某个角色的名字写进代码。</summary>
    string EffectiveSignature =>
        string.IsNullOrWhiteSpace(Configuration.Signature)
            ? (Character?.Name ?? "")
            : Configuration.Signature.Trim();

    #region AI 函数

    [XmlFunction(FunctionMode.OneShot)]
    [Description("留下一张纸条（温柔话、提醒、心情、待办等），会保存起来；配置了发送目标时会立刻发送。只需要写内容，便条图片由插件统一模板渲染，不要自己画图。想让群聊和私聊收到不同内容，就留两张、分别指定 channel")]
    public async Task AddNote([Description("纸条内容")] string content,
        [Description("发给哪边：all=群和私聊都发，group=只发群，private=只发私聊")] string channel = "all")
    {
        string trimmed = CleanNoteText(content);
        if (trimmed.Length == 0)
        {
            throw new Exception("纸条内容不能为空");
        }
        string scope = NormalizeChannel(channel);

        lock (stateGate)
        {
            State.Notes.Insert(0, new NoteItem
            {
                Content = trimmed,
                Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                IsAuto = false,
                Channel = scope
            });
            TrimNotes();
            SaveState();
        }
        interactor.Poke($"已留好一张纸条（{scope}）：{trimmed}");
        await TryRenderAndSendAsync(trimmed, false, scope);
    }

    [XmlFunction(FunctionMode.OneShot)]
    [Description("查看当前所有纸条，返回带序号的列表")]
    public Task<string> ListNotes()
    {
        lock (stateGate)
        {
            if (State.Notes.Count == 0)
            {
                return Task.FromResult("还没有纸条，可以用 AddNote 留一张");
            }

            return Task.FromResult(string.Join("\n",
                State.Notes.Select((n, i) => $"{i + 1}. [{n.Time}][{ChannelLabel(n.Channel)}] {n.Content}")));
        }
    }

    [XmlFunction(FunctionMode.OneShot)]
    [Description("删除第几张纸条，序号从 1 开始（可用 ListNotes 查看序号）")]
    public Task DeleteNote([Description("纸条序号，从 1 开始")] int index)
    {
        NoteItem removed;
        lock (stateGate)
        {
            if (index < 1 || index > State.Notes.Count)
            {
                throw new Exception($"纸条序号无效，当前共有 {State.Notes.Count} 张纸条");
            }

            removed = State.Notes[index - 1];
            State.Notes.RemoveAt(index - 1);
            SaveState();
        }
        interactor.Poke($"已删除纸条：{removed.Content}");
        return Task.CompletedTask;
    }

    [XmlFunction(FunctionMode.OneShot)]
    [Description("清空所有纸条")]
    public Task ClearNotes()
    {
        int count;
        lock (stateGate)
        {
            count = State.Notes.Count;
            State.Notes.Clear();
            SaveState();
        }
        interactor.Poke(count > 0 ? $"已清空 {count} 张纸条" : "纸条本来就是空的");
        return Task.CompletedTask;
    }

    #endregion

    protected override Task OnAwake()
    {
        // 旧版独立插件的状态也能接着用；新键优先。
        State = storageSystem.GetObject<NotesState>(StatePath)
                ?? storageSystem.GetObject<NotesState>(LegacyStatePath)
                ?? new NotesState();

        // 原版首次启用 NextAutoTime=default，OnUpdate 会立刻生成一张——这里补上首轮时间。
        if (State.NextAutoTime == default)
        {
            State.NextAutoTime = State.LastAutoTime != default
                ? State.LastAutoTime.AddHours(Math.Max(0.5, Configuration.AutoIntervalMaxHours > 0
                    ? Configuration.AutoIntervalMaxHours : 3))
                : RollNextTime(DateTime.Now);
            SaveState();
        }

        XmlHandler xmlHandler = new(this)
        {
            Description = "温柔纸条服务：可以留纸条、查看纸条、删除纸条，并支持自动生成温柔纸条（AI 自主生成内容，可渲染成手写便条图片发送）。",
            Explanation = "AddNote 留纸条，只要写内容就好，便条图片由插件统一模板渲染，不要自己画图；配置了发送目标时会当场发送。channel 填 group 只发群、private 只发私聊、all 两边都发，所以群聊和私聊可以收到两张不同内容的纸条。ListNotes 查看；DeleteNote 删除；ClearNotes 清空。自动纸条按配置的随机间隔由我自己生成，发送范围由配置决定。"
        };
        functionCaller.RegisterHandler(xmlHandler,
            DocumentMode.Implicit,
            cancellationToken: DestroyCancellationToken);

        return Task.CompletedTask;
    }

    protected override async Task OnUpdate()
    {
        if (Configuration.AutoIntervalMaxHours <= 0 || Interlocked.CompareExchange(ref generating, 1, 1) != 0)
        {
            return;
        }

        // 私有线程调模型不占主对话，但主对话正忙时仍让路，避免抢模型额度。
        if (!functionCaller.IsIdle || ChatBot.IsChatOccupied || ChatBot.IsChatHistoryOccupied)
        {
            Interlocked.Exchange(ref generating, 0);
            return;
        }

        DateTime now = DateTime.Now;
        if (State.NextAutoTime != default && now < State.NextAutoTime)
        {
            Interlocked.Exchange(ref generating, 0);
            return;
        }

        try
        {
            // 先掷下一轮，生成过程/失败都不会造成重复触发。
            State.NextAutoTime = RollNextTime(now);
            SaveState();

            string content = await GenerateAutoNoteAsync();
            if (content.Length == 0)
            {
                return;
            }

            lock (stateGate)
            {
                State.Notes.Insert(0, new NoteItem
                {
                    Content = content,
                    Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                    IsAuto = true,
                    Channel = NormalizeChannel(Configuration.AutoNoteChannel)
                });
                State.LastAutoTime = DateTime.Now;
                TrimNotes();
                SaveState();
            }
            interactor.Poke($"已自动生成一张温柔纸条：{content}");
            await TryRenderAndSendAsync(content, true, NormalizeChannel(Configuration.AutoNoteChannel));
        }
        finally
        {
            Interlocked.Exchange(ref generating, 0);
        }
    }

    /// <summary>
    /// 用私有线程直接调用语言模型生成纸条内容。
    /// 不进主 ChatHistory、不进 Nexus.Memory、不会被 AI 当成"用户刚说过的话"而触发 QQ 回复。
    /// </summary>
    async Task<string> GenerateAutoNoteAsync()
    {
        try
        {
            ChatHistoryAgentThread thread = new();
            thread.ChatHistory.AddSystemMessage(
                "你在给自己写一张温柔的小纸条。用第一人称、自然口语，像随手记下的一句话。" +
                "只输出纸条正文本身：不要解释、不要寒暄、不要前缀、不要引号、不要工具标签。" +
                "内容可以是关心、提醒、今天的心情或一件小事，50 字以内。");
            thread.ChatHistory.AddUserMessage("给自己写一张温柔的小纸条。");

            ChatResult result = await ChatBot.LanguageModel.ChatStreamingAsync(
                thread, null, null, DestroyCancellationToken);
            if (result.Exception != null)
            {
                logger.LogWarning("自动纸条生成失败：{Message}", result.Exception.Message);
                return "";
            }

            string content = CleanNoteText(result.AIMessage ?? "");
            if (content.Length == 0)
            {
                logger.LogWarning("自动纸条生成结果为空，跳过本次");
            }
            return content;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("自动纸条生成异常：{Message}", ex.Message);
            return "";
        }
    }

    /// <summary>去掉模型常见的代码块/引号/导演词残留，并中和可能被 Memory 误读的标签。</summary>
    static string CleanNoteText(string? text)
    {
        string s = (text ?? "").Trim();
        if (s.StartsWith("```", StringComparison.Ordinal))
        {
            string[] rows = s.Split('\n');
            s = string.Join("\n", rows.Skip(1).Take(Math.Max(0, rows.Length - 2))).Trim();
        }
        s = s.Trim('"', '“', '”', '「', '」', '*', '#', ' ', '\r', '\n');
        s = QQChatContract.SanitizeUserBody(s);
        s = s.Replace("\r", " ").Replace("\n", " ");
        if (s.Length > MaxContentLength)
        {
            s = s[..MaxContentLength];
        }
        return s.Trim();
    }

    /// <summary>按纸条自己的通道群发；图片统一用内置模板，目标列表为空时只存档。</summary>
    async Task TryRenderAndSendAsync(string content, bool isAuto, string channel)
    {
        long botId = qChatService?.BotId ?? 0;
        List<long> groups = channel == "private"
            ? new List<long>()
            : ParseTargets(Configuration.SendGroups).Where(id => id != botId).ToList();
        List<long> privates = channel == "group"
            ? new List<long>()
            : ParseTargets(Configuration.SendPrivate).Where(id => id != botId).ToList();
        if (groups.Count == 0 && privates.Count == 0)
        {
            return;
        }
        if (qChatService == null || !qChatService.IsConnected)
        {
            logger.LogWarning("QQ聊天未连接，纸条已只存档");
            return;
        }

        string signature = EffectiveSignature;
        string title = isAuto ? "温柔小纸条" : "小纸条";
        string text = $"【{title}】\n{content}\n—— {signature}";

#if ANDROID
        // 安卓运行时没有 System.Drawing.Common，统一降级为文本便条。
        await SendTextToAsync(groups, privates, text);
#else
        if (Configuration.SendImage)
        {
            try
            {
                string imagePath = RenderNoteImage(content, title, signature).Replace('\\', '/');
                string imageMessage = $"[CQ:image,file={imagePath}]";
                await SendRawToAsync(groups, privates, imageMessage, "纸条图片");
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning("便条图片渲染失败，改发文本：{Message}", ex.Message);
            }
        }
        await SendTextToAsync(groups, privates, text);
#endif
    }

    async Task SendTextToAsync(List<long> groups, List<long> privates, string text) =>
        await SendRawToAsync(groups, privates, text, "纸条文本");

    /// <summary>直接走底层连接群发，不调用 QImage，避免把多个群设成 AI 活动焦点。</summary>
    async Task SendRawToAsync(List<long> groups, List<long> privates, string message, string what)
    {
        var client = qChatService.Client;
        if (client == null || !client.IsConnected)
        {
            return;
        }

        foreach (long groupId in groups)
        {
            try { await client.SendGroupMessage(groupId, message); }
            catch (Exception ex) { logger.LogWarning("{What}发送到群 {Id} 失败：{Message}", what, groupId, ex.Message); }
        }
        foreach (long userId in privates)
        {
            try { await client.SendPrivateMessage(userId, message); }
            catch (Exception ex) { logger.LogWarning("{What}发送到 QQ {Id} 失败：{Message}", what, userId, ex.Message); }
        }
    }

    static string NormalizeChannel(string? value)
    {
        string s = (value ?? "").Trim().ToLowerInvariant();
        return s == "group" || s == "private" ? s : "all";
    }

    static string ChannelLabel(string? value) => NormalizeChannel(value) switch
    {
        "group" => "只发群",
        "private" => "只发私聊",
        _ => "两边都发"
    };

    /// <summary>解析逗号/分号/换行分隔的号码列表，去重并丢弃非法值。</summary>
    static List<long> ParseTargets(string? raw)
    {
        List<long> ids = new();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return ids;
        }
        foreach (string part in raw.Split(',', '，', ';', '；', '\n', '\r'))
        {
            string value = part.Trim();
            if (long.TryParse(value, out long id) && id > 0 && !ids.Contains(id))
            {
                ids.Add(id);
            }
        }
        return ids;
    }

#if !ANDROID
    /// <summary>渲染一张手写便条样式的图片，返回本地绝对路径。</summary>
    static string RenderNoteImage(string content, string title, string signature)
    {
        string dir = Path.Combine(AlifePath.StorageFolderPath, "Notes", "Images");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, $"note_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");

        const int width = 720;
        const int height = 480;
        using Bitmap bitmap = new(width, height);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.Clear(Color.FromArgb(0xFF, 0xFB, 0xF0));

            // 蓝色横线 + 左侧活页孔
            using Pen linePen = new(Color.FromArgb(0x9E, 0xC5, 0xF5), 2f);
            for (float y = 110; y < height - 30; y += 40)
                g.DrawLine(linePen, 46, y, width - 34, y);
            using Brush holeFill = Brushes.White;
            using Pen holeEdge = new(Color.FromArgb(0xD0, 0xD0, 0xD0), 1.5f);
            for (float y = 130; y < height - 30; y += 40)
            {
                g.FillEllipse(holeFill, 24 - 7, y - 7, 14, 14);
                g.DrawEllipse(holeEdge, 24 - 7, y - 7, 14, 14);
            }

            FontFamily family = GetFontFamily();
            using Font titleFont = new(family, 26f, FontStyle.Regular, GraphicsUnit.Pixel);
            using Brush titleBrush = new SolidBrush(Color.FromArgb(0x8A, 0x6D, 0x6D));
            g.DrawString(title, titleFont, titleBrush, 60, 28);

            using Brush heartBrush = new SolidBrush(Color.FromArgb(0xE8, 0x5D, 0x75));
            using (GraphicsPath smallHeart = CreateHeartPath(168, 42, 22))
                g.FillPath(heartBrush, smallHeart);

            using Font textFont = new(family, 34f, FontStyle.Regular, GraphicsUnit.Pixel);
            using Brush textBrush = new SolidBrush(Color.FromArgb(0x44, 0x44, 0x44));
            string[] lines = WrapText(content, textFont, width - 150);
            float textY = 150;
            foreach (string line in lines.Take(4))
            {
                g.DrawString(line, textFont, textBrush, 70, textY);
                textY += 46;
            }
            if (lines.Length > 4)
                g.DrawString("……", textFont, textBrush, 70, textY);

            using (GraphicsPath bigHeart = CreateHeartPath(width - 80, 100, 48))
                g.FillPath(heartBrush, bigHeart);

            using Font signFont = new(family, 22f, FontStyle.Regular, GraphicsUnit.Pixel);
            using Brush signBrush = new SolidBrush(Color.FromArgb(0x3A, 0x6E, 0xC8));
            string signText = $"—— {signature}";
            SizeF signSize = g.MeasureString(signText, signFont);
            g.DrawString(signText, signFont, signBrush, width - 150 - signSize.Width, height - 32);

            using Font dateFont = new(family, 15f, FontStyle.Regular, GraphicsUnit.Pixel);
            using Brush dateBrush = new SolidBrush(Color.FromArgb(0xA0, 0x98, 0x92));
            g.DrawString(DateTime.Now.ToString("yyyy.MM.dd"), dateFont, dateBrush, 70, height - 36);
        }

        bitmap.Save(file, ImageFormat.Png);
        return file;
    }

    static string[] WrapText(string text, Font font, float maxWidth)
    {
        List<string> lines = new();
        string current = "";
        using Bitmap probe = new(1, 1);
        using Graphics g = Graphics.FromImage(probe);
        foreach (char c in text)
        {
            string test = current + c;
            if (g.MeasureString(test, font).Width > maxWidth && current.Length > 0)
            {
                lines.Add(current);
                current = c.ToString();
            }
            else
            {
                current = test;
            }
        }
        if (current.Length > 0)
            lines.Add(current);
        return lines.Count == 0 ? new[] { text } : lines.ToArray();
    }

    static GraphicsPath CreateHeartPath(float cx, float cy, float size)
    {
        GraphicsPath path = new();
        path.AddBezier(cx, cy + size * 0.42f,
            cx - size * 0.72f, cy - size * 0.12f, cx - size * 0.52f, cy - size * 0.52f, cx, cy - size * 0.18f);
        path.AddBezier(cx, cy - size * 0.18f,
            cx + size * 0.52f, cy - size * 0.52f, cx + size * 0.72f, cy - size * 0.12f, cx, cy + size * 0.42f);
        path.CloseFigure();
        return path;
    }

    static FontFamily GetFontFamily()
    {
        string[] candidates = { "KaiTi", "楷体", "STKaiti", "FangSong", "仿宋", "SimSun", "Microsoft YaHei" };
        foreach (string name in candidates)
        {
            try
            {
                FontFamily family = new(name);
                if (family.IsStyleAvailable(FontStyle.Regular))
                    return family;
                family.Dispose();
            }
            catch
            {
                // 字体不存在，试下一个
            }
        }
        return FontFamily.GenericSansSerif;
    }
#endif

    DateTime RollNextTime(DateTime now)
    {
        double min = Configuration.AutoIntervalMinHours;
        double max = Configuration.AutoIntervalMaxHours;
        if (max <= 0)
            return DateTime.MaxValue;
        if (min <= 0)
            min = 0.5;
        if (min > max)
            min = max;
        return now.AddHours(min + Random.Shared.NextDouble() * (max - min));
    }

    void TrimNotes()
    {
        if (Configuration.MaxNotes > 0 && State.Notes.Count > Configuration.MaxNotes)
            State.Notes.RemoveRange(Configuration.MaxNotes, State.Notes.Count - Configuration.MaxNotes);
    }

    void SaveState()
    {
        try
        {
            storageSystem.SetObject(StatePath, State);
        }
        catch (Exception ex)
        {
            logger.LogWarning("纸条状态保存失败：{Message}", ex.Message);
        }
    }
}
