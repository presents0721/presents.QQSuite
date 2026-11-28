# presents.QQSuite · QQ 全能套件

把 QQ 聊天、QQ 单向发送、QQ 群聊管家、QQ 群文件管家、QQ 工具箱、QQ 增强、QQ 空间、QQ 分享卡片、视频解析、Pixiv 图片、JM 漫画、表情包、跨群转发与群聊日报整合进一个插件，共 14 个功能卡片，全部复用同一条 OneBot v11 连接；在「功能检视 → QQ 全能套件」里可逐个开关，也可一键全开。兼容 NapCat、SnowLuma、LLOneBot 与新旧版 QQ。

## 子模块

- `Alife.Function.QChat` —— QQ 聊天
- `QQSuite.ChatSender` —— QQ 单向发送（复用聊天连接，只发不收）
- `Alife.QQEnhance` —— 贴表情 / 点赞 / 撤回 / 禁言 / 戳一戳 / 音乐与 B站卡片 / 互动提示
- `Alife.Qzone` —— QQ 空间
- `Suran.GroupManager`、`Suran.GroupFileManager` —— 群聊与群文件管理
- `Suran.DailyReport` —— 群聊日报
- `Suran.ShareArk`、`Suran.VideoShare`、`Suran.PixivShare`、`Suran.JmShare`、`Suran.MemePack`、`Suran.QQForward` —— 分享卡片与媒体
- `YuYang.QQTools` —— QQ 工具箱

## 安装

解压后目录名必须与插件 id 一致（`presents.QQSuite`），放到 Alife 的 `Storage/Plugins/` 下，重启后由客户端自行编译加载。需要已连接的 OneBot v11 实现（NapCat / SnowLuma / LLOneBot）。

## 5.2.x 更新与优化

### 5.2.6（最新）

- **QQ 正文进 Nexus.Memory**：私聊/群聊正文改走 `ChatBot.ChatAsync(text, breakLast:false)` 装载成普通 User 消息，触发 ChatHistoryAdd → 引擎归档；新增 `QQChatContract.cs` 做正文消毒（中和 `[源(`/`[主动轮]`/`[记忆中枢·`/伪造 `[QQ号(昵称)]：` 等保留标记，避免整条被丢或事实错归属）与频道标签（空名不留逗号、私聊不拿号码兜底昵称）。机械信息（上下文/回复提示/回话坐标）走 Observe 当轮可见、不进长期记忆；工具回执仍走 Poke。
- **注入词第一人称化**：所有注入给 AI 的提示词改成第一人称自然表达（"想回的话，就发到群 X：qchat…""我回 QQ 消息时喜欢极简短句…"），去掉"要回话用…""必须…不要…"这类命令口吻，减轻提示词对 AI 判断的影响；回话坐标/工具名保留，改的是语气不是能力。
- **会话焦点与串台治理**：私聊无条件抢占焦点、休眠所有群消息缓冲；非焦点群消息一律不概率注入、只留作上下文；单焦点开启时关掉 5% 随机注入。换群时补该群近期上下文（带 `[QQ上下文]` 边界），切群接得上话。
- **图片不再吐长 URL**：静态图下载到本机临时目录，只把 `[图片: 本地路径]` 短提示交给 AI，图床长链接不进上下文（AI 用 LoadImage 看原图）；动图改按文件头判定（QQ 图床直链不含 "gif" 字样，旧判断必失败），均匀抽帧拼图；下载失败降级为 `[图片]`。历史消息查询的展示文本同样过滤长 URL，合并转发仍保留原图重发能力。
- **隐私清理**：源码与发布包不含任何本机绝对路径、账号、Token；测试函数不再内置群号，改由调用方传入。

### 5.2.5

- 语音转文字接入框架 SenseVoice：从 WAV 直接解析 PCM16（任意采样率线性重采样到 16k）流式喂识别器，provider 为空/解码异常时回退本机 whisper。QQ 语音不再依赖 whisper-cli 路径存在，全程本地、音频不出网。

### 5.2.4

- 适配新版客户端的流式接口；群消息可配"换会话时带上上下文"；注入提示词默认值收敛；语音/图片处理链路整理。

### 5.2.2

- 适配 Alife v5.2.0 的 `ChatStreamingAsync` 新签名：QQ 空间与群聊日报改用 `ChatResult`（异常需显式检查，不再从调用处抛出），修掉新版客户端上的编译/运行失败。
- 新增「语音转文字」：优先用框架本地 SenseVoice 把 QQ 语音转成文本，识别器不可用时回退本机 whisper.cpp。全程本地、音频不出网；语种默认自动检测（纯英文不会被强行当中文解码）；whisper 程序与模型路径仅在兜底时需要填写。
- 新增「动图抽帧拼图」：GIF 在本地均匀抽帧拼成一张网格图，消息里给出图片路径，AI 用 `LoadImage` 打开即可看到动作序列，解决多模态上游只保留第一帧的问题。静态图不受影响。
- 回复方式改为「直接说话 / 引用」：`QChat` 的函数描述与用法示例不再教 AI 用 `@`，改为提示用 `ReplyRecent` 引用对方——`@` 会打扰人。
- 「群聊附加提示词」新增触发概率，「互动提示」概率默认值下调：`0` = 从不注入，`100` = 每条都注入。文案本身保留，随时调回来；记忆插件已经记住这些规则时可以长期设为 0。
- 提示词与配置默认值不再写死任何本机绝对路径。

### 5.2.1

- 修复 NapCat 上「检索群历史消息」必然失败：`get_group_msg_history` 传 `message_seq=null` 会被判 schema 错误（retcode 1400），现在要最新消息时整个键都不发。
- 群文件下载失败提示改为指向「NapCat 未适配本机 QQ 版本」，不再误提示「需启用 packetBackend」。
- 实测 Bot 为普通成员（非管理员）也能检索群历史、列群文件、取下载直链并真实下载文件。

### 5.2.0

- 新增「QQ 单向发送」：复用 QQ 聊天的同一 OneBot 连接只发不收，提供 `QChatSend` / `QChatSendFile` / `QChatSendImage`（含表情库匹配）。
- 各模块注入提示词精简约 43%，删除与 QQ 聊天重复的 CQ 码/身份文档；表情库列表注入加 30 分类 / 60 独立表情上限。

## 依赖

manifest 声明：`FunctionCaller` / `Speech` / `MessageFilter` / `SystemEvent` / `AIModelUtility` / `Vision`。

## 隐私与数据

- 运行时产生的 `out/`、`jm/`、`meme/`、`state.json`、`credentials.json`、`*.log` 等不进仓库/发布包。
- 语音转文字与动图抽帧全部在本机完成：语音不经过任何第三方接口，动图只从 QQ 图床下载，处理完即删。
- 发布源码不含任何本机绝对路径、账号与 Token；whisper 的程序/模型路径由使用者自己在配置里填写（仅 SenseVoice 不可用时兜底）。
