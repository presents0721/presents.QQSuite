using System.ComponentModel;

namespace QQSuite.Core;

public record QChatServiceConfig
{
    [DisplayName("机器人QQ号")]
    [Description("OneBot 协议端登录的机器人 QQ 号，用于识别 @ 与戳一戳")]
    public long BotId { get; set; }

    [DisplayName("主人QQ号")]
    [Description("最高权限账号，部分管理功能会校验")]
    public long OwnerId { get; set; }

    [DisplayName("连接地址")]
    [Description("OneBot v11 的 WebSocket 地址，例如 ws://127.0.0.1:3001")]
    public string Url { get; set; } = "ws://127.0.0.1:3001";

    [DisplayName("连接令牌")]
    [Description("协议端配置了 Access Token 时填写，没有就留空")]
    public string Token { get; set; } = "";

    [DisplayName("自动重连间隔(秒)")]
    [Description("连接断开后每隔多少秒尝试重连")]
    public int AutoReconnectSeconds { get; set; } = 60;

    [DisplayName("通用附加提示词")]
    [Description("所有 QQ 消息都会附加给 AI 的提示词，适合写人设和回复风格")]
    public string AppendDocumentPrompt { get; set; } =
        "我回 QQ 消息时喜欢极简短句（0-20字），这样才自然。群里热闹，我一般只挑跟自己有关的接一句，不凑热闹、不刷屏；回别人就直接说，不带 @。";

    [DisplayName("私聊附加提示词")]
    [Description("收到私聊消息时额外附加给 AI 的提示词")]
    public string AppendPrivateChatPrompt { get; set; } = "(我回他一两句短的就好)";

    [DisplayName("群聊附加提示词")]
    [Description("收到群聊消息时额外附加给 AI 的提示词")]
    public string AppendGroupChatPrompt { get; set; } = "(群里我挑@我或喊我的应一句，一两句短的就好，不插话不刷屏)";

    [DisplayName("群聊提示词概率(%)")]
    [Description("上面那段群聊提示词每次推送时附加的概率，0=从不附加，100=每次都附加。记忆插件已经能记住这些规则时设 0 即可；文案本身保留，随时调回来")]
    public int GroupChatPromptProbability { get; set; } = 0;

    [DisplayName("语音转文字")]
    [Description("开启后优先用框架本地的 SenseVoice 把语音转成文字（中文更准、速度快），识别器不可用时回退本机 whisper.cpp。全程本地运行、不出网；默认关闭")]
    public bool VoiceToTextEnabled { get; set; }

    [DisplayName("QQ侧语音转文字(手机端)")]
    [Description("优先让协议端用 QQ 自带的语音转文字（fetch_ptt_text），成功就直接把文字交给 AI，不需要本机识别引擎；协议端不支持时才回退 SenseVoice/whisper。手机端建议开启")]
    public bool UseQqPttText { get; set; } = true;

    [DisplayName("whisper-cli 路径（兜底）")]
    [Description("whisper.cpp 命令行程序（whisper-cli.exe）的绝对路径，只有 SenseVoice 不可用时才会用到，例如 <whisper.cpp 解压目录>\\whisper-cli.exe。留空则框架识别器不可用时无法回退")]
    public string WhisperCliPath { get; set; } = "";

    [DisplayName("whisper 模型路径（兜底）")]
    [Description("ggml 模型文件的绝对路径，只有 SenseVoice 不可用时才会用到，例如 <whisper.cpp 解压目录>\\models\\ggml-tiny.bin。tiny 约 74MB 精度一般；base/small 更准但更慢")]
    public string WhisperModelPath { get; set; } = "";

    [DisplayName("语音识别语言")]
    [Description("传给 whisper 的 -l 参数。默认 auto 自动判断语种，纯英文语音不会被强行当中文解码；固定填 zh 会省约 0.5 秒，但英文语音会整句失败")]
    public string WhisperLanguage { get; set; } = "auto";

    [DisplayName("语音识别提示词")]
    [Description("传给 whisper 的 --prompt。实测对简体化没有稳定效果，还会改变个别词的拼写，建议留空；后续可用来放专有名词热词表")]
    public string WhisperPrompt { get; set; } = "";

    [DisplayName("语音识别线程数")]
    [Description("whisper 使用的 CPU 线程数，太高会和 QQ 抢 CPU")]
    public int WhisperThreads { get; set; } = 4;

    [DisplayName("语音识别超时(秒)")]
    [Description("单条语音最长等多久，超时就放弃识别并保留 [语音] 占位符")]
    public int VoiceToTextTimeoutSeconds { get; set; } = 30;

    [DisplayName("图片本地预览")]
    [Description("默认开启。收到静态图片时从 QQ 图床下载到本机临时目录，把「本地路径 + LoadImage 用法」写进消息，图床长链接绝不进对话上下文（省 token）。关闭后静态图只留 [图片] 占位符。GIF 走下面的抽帧拼图")]
    public bool ImagePreviewEnabled { get; set; } = true;

    [DisplayName("动图抽帧拼图")]
    [Description("收到 GIF 时在本地均匀抽帧拼成一张静图，并把图片路径写进消息（AI 用 LoadImage 打开）。多模态上游只会看到第一帧，不开这个等于只看开头。关闭则保持原占位符")]
    public bool GifSheetEnabled { get; set; } = true;

    [DisplayName("动图抽帧数量")]
    [Description("每张 GIF 均匀抽取多少帧拼成网格图，3-16。9~12 一般够用，越大越费 token")]
    public int GifSheetSamples { get; set; } = 12;

    [DisplayName("动图大小上限(MB)")]
    [Description("超过这个大小的 GIF 不下载不处理，回退成普通图片占位符")]
    public int GifSheetMaxMb { get; set; } = 8;

    [DisplayName("屏蔽群号")]
    [Description("完全屏蔽这些群的任何消息，多个群号用逗号分隔")]
    public string IgnoredGroup { get; set; } = "";

    [DisplayName("常驻监听群(白名单)")]
    [Description("这些群永远保持监听：每条消息都按已激活接收，不会被自动关闭监听，回复后也不会关闭；多个群号用英文逗号分隔。屏蔽群号优先于这里")]
    public string WhitelistGroup { get; set; } = "";

    [DisplayName("唤醒词")]
    [Description("群消息包含这些词时激活群监听，多个词用逗号分隔；真正 @ 机器人也会唤醒")]
    public string WakingWords { get; set; } = "";

    [DisplayName("自动参与概率")]
    [Description("群未激活时，每条群消息自动激活监听的随机概率（0-1）")]
    public float ProactiveChatProbability { get; set; }

    [DisplayName("未激活缓存条数")]
    [Description("群未激活时也始终缓存的消息条数，激活时会一并送给 AI 作为聊天背景")]
    public int PerBufferSize { get; set; } = 5;

    [DisplayName("激活缓存上限")]
    [Description("群激活状态下最多暂存多少条消息，溢出立即推送；-1 表示不限")]
    public int MaxBufferMessages { get; set; } = -1;

    [DisplayName("推送间隔(秒)")]
    [Description("群监听激活后，隔多少秒把暂存的消息推送给 AI")]
    public float FlushInterval { get; set; } = 12f;

    [DisplayName("消息防抖")]
    [Description("开启后每收到新消息就重置推送倒计时，等安静下来再推送")]
    public bool DebounceEnabled { get; set; }

    [DisplayName("唤醒时立即推送")]
    [Description("遇到唤醒词或 @ 时立即推送缓存消息，不必等推送间隔")]
    public bool PushOnWakeUp { get; set; }

    [DisplayName("单一群焦点(防串台)")]
    [Description("强烈建议开启：激活某个群时自动休眠其它群，避免「正在A群聊天却把B群消息也注入」导致回复串台、私聊被群号污染。其它群消息仍会缓存为背景，被@或喊唤醒词时可随时切过去，不会漏消息。常驻监听群不受影响。")]
    public bool SingleGroupFocus { get; set; } = true;

    [DisplayName("回复后关闭监听")]
    [Description("AI 回复后立即关闭该群的群消息监听")]
    public bool CloseGroupAfterReply { get; set; }

    [DisplayName("自动关闭监听(分钟)")]
    [Description("长时间没有触发唤醒条件时，自动关闭群消息监听的时间")]
    public float AutoCloseMinutes { get; set; } = 4f;

    [DisplayName("私聊防抖(秒)")]
    [Description("私聊时等待多少秒再推送，避免用户连续发多条消息被打断")]
    public float PrivateDebounceTime { get; set; }

    [DisplayName("展开合并转发内容")]
    [Description("收到合并转发消息时自动读取其中的聊天记录，让 AI 直接看到每条内容和发送者，无需额外调用 QForward")]
    public bool ExpandForwardMessages { get; set; } = true;

    // ===== 唤醒治理增强（对齐 Present 专用版，默认值不影响老用户既有行为）=====

    [DisplayName("屏蔽QQ号(黑名单)")]
    [Description("完全屏蔽这些人的任何消息（群聊+私聊），多个QQ号用逗号分隔。黑名单优先级最高，命中即不唤醒也不进上下文。留空不启用。")]
    public string IgnoredSenders { get; set; } = "";

    [DisplayName("只响应QQ号(白名单)")]
    [Description("群聊里只让这些人的消息唤醒 AI，其他人的消息仍进背景缓存作上下文但不唤醒；多个QQ号用逗号分隔。留空=不限制任何人。私聊不受此项限制（私聊天然找你）。黑名单优先于此项。")]
    public string AllowedSenders { get; set; } = "";

    [DisplayName("被@唤醒")]
    [Description("群消息 @ 了机器人时唤醒并抢占焦点。默认开启；关闭后只能靠主人发言/唤醒词/常驻群唤醒。")]
    public bool WakeOnAt { get; set; } = true;

    [DisplayName("换会话带上下文")]
    [Description("强烈建议开启：焦点切到新群唤醒时，把这个群最近几条聊天（含你不在时错过的）一起注入，让 AI 一醒来就接得上话。同一群连续消息不重复注入。只存内存，不落盘。")]
    public bool ContextOnSwitch { get; set; } = true;

    [DisplayName("换会话带几条上下文")]
    [Description("焦点切换时最多注入该群最近几条历史消息，1-200，默认 10。调大更全但更费 token；调大后记得同步调大下面的字数上限，否则多出的条数会被截掉。")]
    public int ContextMessages { get; set; } = 10;

    [DisplayName("上下文最大字数")]
    [Description("注入的上下文文本最多多少字，200-20000，默认 4000。填了更多条数却没效果时，多半是这个上限太小，把它调大即可。")]
    public int ContextMaxChars { get; set; } = 4000;
}
