using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Alife.Function.Auditory;

namespace QQSuite.Core;

/// <summary>
/// 本地语音转文字：NapCat 的 get_record 能把 silk 直接转成 wav 并回传 base64，
/// 这里只负责落盘、调 whisper-cli、把结果写回消息文本。全程本机，音频不上传。
/// </summary>
public static class VoiceToText
{
    /// <summary>whisper 是 CPU 密集型，同一时刻只跑一条，避免群里连发语音把机器打满。</summary>
    static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>同一段语音会被历史回溯/重复推送反复遇到，按 file id 缓存，避免重复识别。</summary>
    static readonly ConcurrentDictionary<string, string> Cache = new(StringComparer.Ordinal);

    /// <summary>框架本地识别器（SenseVoice）。由 QChatService 唤醒时注入；为空时走 whisper.cpp。</summary>
    public static IAuditoryModel? Recognizer;

    const int CacheLimit = 200;

    /// <summary>单条语音字节上限，正常 60 秒语音也就几百 KB。</summary>
    const int MaxAudioBytes = 16 * 1024 * 1024;

    static readonly Regex RecordPattern = new(@"\[CQ:record[^\]]*\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>协议端语音转文字结果，按消息 ID 缓存，避免历史回溯重复问。</summary>
    static readonly ConcurrentDictionary<long, string> PttCache = new();

    /// <summary>
    /// 问协议端要 QQ 自带的语音转文字（fetch_ptt_text）。这是手机端唯一不依赖本机模型的通道。
    /// 任何失败（不支持 / 识别不出 / 超时）都返回 null，由调用方走原有本地识别路径。
    /// </summary>
    static async Task<string?> TryQqPttTextAsync(long messageId, OneBotClient client, CancellationToken cancellationToken)
    {
        if (PttCache.TryGetValue(messageId, out string? cached)) return cached;
        try
        {
            JsonElement raw = await client.CallActionRawAsync(
                "fetch_ptt_text", new { message_id = messageId.ToString() }, 8);
            if (raw.ValueKind != JsonValueKind.Object) return null;
            if (raw.TryGetProperty("status", out JsonElement status) && status.GetString() == "failed") return null;
            if (raw.TryGetProperty("retcode", out JsonElement retcode))
            {
                int code = retcode.ValueKind == JsonValueKind.Number && retcode.TryGetInt32(out int n) ? n : -1;
                if (code != 0) return null;
            }

            JsonElement data = raw.TryGetProperty("data", out JsonElement d) ? d : raw;
            string? text = null;
            if (data.ValueKind == JsonValueKind.String) text = data.GetString();
            else if (data.ValueKind == JsonValueKind.Object)
            {
                foreach (string key in new[] { "text", "content", "result", "answer" })
                {
                    if (data.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String)
                    {
                        text = v.GetString();
                        if (string.IsNullOrWhiteSpace(text) == false) break;
                    }
                }
            }
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (PttCache.Count >= CacheLimit) PttCache.Clear();
            PttCache[messageId] = text!;
            return text;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 把文本里的 [CQ:record,...] 换成识别结果。
    /// 未开启 / 失败时返回 null，由调用方回退成占位符，不影响原流程。
    /// </summary>
    public static async Task<string?> TryReplaceAsync(string text, OneBotClient client, QChatServiceConfig? config, CancellationToken cancellationToken = default, long messageId = 0)
    {
        if (config is not { VoiceToTextEnabled: true }) return null;
        if (text.IndexOf("CQ:record", StringComparison.OrdinalIgnoreCase) < 0) return null;

        // 手机端没有 whisper/SenseVoice 时，先问协议端要不要 QQ 自带的语音转文字。
        // 这条只需要 message_id，不需要下载音频、不需要本机模型；不支持就静默回退。
        if (config.UseQqPttText && messageId > 0)
        {
            string? ptt = await TryQqPttTextAsync(messageId, client, cancellationToken);
            if (string.IsNullOrWhiteSpace(ptt) == false)
                return RecordPattern.Replace(text, "[语音: " + ptt.Trim() + "]");
        }

        string cli = config.WhisperCliPath?.Trim() ?? "";
        string model = config.WhisperModelPath?.Trim() ?? "";
        if (Recognizer == null && (!File.Exists(cli) || !File.Exists(model))) return null;

        StringBuilder sb = new(text.Length + 64);
        int last = 0;
        bool replaced = false;
        foreach (Match match in RecordPattern.Matches(text))
        {
            string file = FieldValue(match.Value, "file");
            string recognized = "";
            if (file.Length > 0)
            {
                try { recognized = await TranscribeAsync(file, client, config, cli, model, cancellationToken); }
                catch { recognized = ""; }
            }
            sb.Append(text, last, match.Index - last);
            sb.Append(recognized.Length > 0 ? "[语音: " + recognized + "]" : "[语音]");
            last = match.Index + match.Length;
            replaced = true;
        }
        if (replaced == false) return null;
        sb.Append(text, last, text.Length - last);
        return sb.ToString();
    }

    static async Task<string> TranscribeAsync(string file, OneBotClient client, QChatServiceConfig config, string cli, string model, CancellationToken cancellationToken)
    {
        if (Cache.TryGetValue(file, out string? cached)) return cached;

        OneBotFile? record = await client.GetRecord(file, "wav");
        if (record == null) return "";

        byte[] data;
        if (string.IsNullOrEmpty(record.Base64) == false)
        {
            try { data = Convert.FromBase64String(record.Base64); }
            catch { return ""; }
        }
        else if (string.IsNullOrEmpty(record.Path) == false && File.Exists(record.Path))
        {
            data = await File.ReadAllBytesAsync(record.Path, cancellationToken);
        }
        else
        {
            return "";
        }

        // 太短基本是空音频，太大说明不是正常语音（或接口回了别的东西）
        if (data.Length < 64 || data.Length > MaxAudioBytes) return "";

        string dir = Path.Combine(Path.GetTempPath(), "QQSuite-voice");
        Directory.CreateDirectory(dir);
        string wavPath = Path.Combine(dir, Path.GetRandomFileName() + ".wav");
        try
        {
            await File.WriteAllBytesAsync(wavPath, data, cancellationToken);
            await Gate.WaitAsync(cancellationToken);
            try
            {
                // 优先 SenseVoice（框架本地识别器）；解析不了/没人声时回退 whisper
                string text;
                if (Recognizer != null)
                {
                    string? sv = await RunSenseVoiceAsync(wavPath, cancellationToken);
                    text = sv ?? await RunWhisperAsync(cli, model, wavPath, config, cancellationToken);
                }
                else
                {
                    text = await RunWhisperAsync(cli, model, wavPath, config, cancellationToken);
                }
                if (text.Length > 0)
                {
                    if (Cache.Count >= CacheLimit) Cache.Clear();
                    Cache[file] = text;
                }
                return text;
            }
            finally
            {
                Gate.Release();
            }
        }
        finally
        {
            try { File.Delete(wavPath); } catch { }
        }
    }

    /// <summary>SenseVoice 模板句幻觉（训练语料里大量视频结尾/直播口播）。整句命中才丢。</summary>
    static readonly string[] Boilerplate =
    [
        "请不吝点赞", "点赞订阅", "订阅转发", "点亮小铃铛", "打赏", "字幕由", "字幕组",
        "感谢观看", "谢谢观看", "谢谢收看", "谢谢大家观看",
    ];

    /// <summary>
    /// SenseVoice 转写：读 WAV（PCM16，任意采样率线性重采样到 16k）→ 流式喂识别器（内置 VAD）。
    /// 返回 null = 解析不了（调用方回退 whisper）；返回 "" = 明确没人声。
    /// </summary>
    static async Task<string?> RunSenseVoiceAsync(string wavPath, CancellationToken ct)
    {
        IAuditoryModel? provider = Recognizer;
        if (provider == null) return null;

        float[]? samples = await Task.Run(() => ReadWavPcm16k(wavPath), ct).ConfigureAwait(false);
        if (samples == null) return null;
        if (samples.Length < 1600) return "";

        var sb = new StringBuilder();
        IAudioRecognizer rec = provider.CreateAudioRecognizer();
        try
        {
            rec.Recognized += t =>
            {
                string line = (t ?? "").Trim();
                if (line.Length == 0) return;
                string lower = line.ToLowerInvariant();
                foreach (string junk in Boilerplate)
                {
                    if (lower.Contains(junk, StringComparison.Ordinal) && line.Length <= 30) return;
                }
                sb.Append(line).Append('。');
            };

            // 30 秒超时：识别器空转不返回时按"不可用"处理（回退 whisper）
            await Task.Run(() =>
            {
                const int step = 3200;   // 200ms
                for (int i = 0; i < samples.Length; i += step)
                {
                    int n = Math.Min(step, samples.Length - i);
                    rec.AcceptWaveform(samples[i..(i + n)], n);
                    ct.ThrowIfCancellationRequested();
                }

                rec.Flush();
            }, ct).WaitAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);

            // VAD 空输出但音频有能量（唱歌/强 BGM）→ 回退 whisper
            float peak = 0f;
            for (int i = 0; i < samples.Length; i += 16)
            {
                float a = Math.Abs(samples[i]);
                if (a > peak) peak = a;
            }
            if (sb.Length == 0 && peak > 0.02f) return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            provider.DestroyAudioRecognizer(rec); // 新 API：不再 IDisposable，由 model 销毁
        }

        return sb.ToString().Trim();
    }

    /// <summary>极简 WAV 解析：PCM16 → float[]，多声道混合，非 16k 线性重采样。</summary>
    static float[]? ReadWavPcm16k(string path)
    {
        try
        {
            byte[] d = File.ReadAllBytes(path);
            if (d.Length < 44) return null;
            if (d[0] != 'R' || d[1] != 'I' || d[2] != 'F' || d[3] != 'F') return null;
            if (d[8] != 'W' || d[9] != 'A' || d[10] != 'V' || d[11] != 'E') return null;

            int channels = 1, rate = 16000, bits = 16;
            int dataOffset = -1, dataLen = 0;

            int p = 12;
            while (p + 8 <= d.Length)
            {
                string id = "" + (char)d[p] + (char)d[p + 1] + (char)d[p + 2] + (char)d[p + 3];
                int size = BitConverter.ToInt32(d, p + 4);
                int body = p + 8;
                if (id == "fmt " && body + 16 <= d.Length)
                {
                    channels = BitConverter.ToInt16(d, body + 2);
                    rate = BitConverter.ToInt32(d, body + 4);
                    bits = BitConverter.ToInt16(d, body + 14);
                }
                else if (id == "data")
                {
                    dataOffset = body;
                    dataLen = Math.Min(size, d.Length - body);
                    break;
                }
                if (size < 0) return null;
                p = body + size + (size % 2);
            }

            if (dataOffset < 0 || dataLen <= 0 || bits != 16 || channels < 1) return null;

            int frames = dataLen / (2 * channels);
            float[] mono = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                int sum = 0;
                for (int c = 0; c < channels; c++)
                    sum += BitConverter.ToInt16(d, dataOffset + (i * channels + c) * 2);
                mono[i] = sum / (float)(channels * 32768);
            }

            if (rate == 16000) return mono;

            double ratio = 16000.0 / rate;
            int outLen = (int)(frames * ratio);
            float[] res = new float[outLen];
            for (int i = 0; i < outLen; i++)
            {
                double src = i / ratio;
                int i0 = (int)src;
                int i1 = Math.Min(frames - 1, i0 + 1);
                double frac = src - i0;
                res[i] = (float)(mono[Math.Min(i0, frames - 1)] * (1 - frac) + mono[i1] * frac);
            }
            return res;
        }
        catch
        {
            return null;
        }
    }

    static async Task<string> RunWhisperAsync(string cli, string model, string wavPath, QChatServiceConfig config, CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = new(cli)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("-m");
        startInfo.ArgumentList.Add(model);
        string language = config.WhisperLanguage?.Trim() ?? "";
        if (language.Length > 0)
        {
            startInfo.ArgumentList.Add("-l");
            startInfo.ArgumentList.Add(language);
        }
        int threads = Math.Clamp(config.WhisperThreads, 1, 16);
        startInfo.ArgumentList.Add("-t");
        startInfo.ArgumentList.Add(threads.ToString(CultureInfo.InvariantCulture));
        // 中文场景下这句提示能让 tiny/base 明显偏向简体输出，不加往往会吐繁体
        string prompt = config.WhisperPrompt?.Trim() ?? "";
        if (prompt.Length > 0)
        {
            startInfo.ArgumentList.Add("--prompt");
            startInfo.ArgumentList.Add(prompt);
        }
        startInfo.ArgumentList.Add("-nt");
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add(wavPath);

        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("whisper 启动失败");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();

        int timeoutSeconds = Math.Clamp(config.VoiceToTextTimeoutSeconds, 5, 300);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch { }
            return "";
        }

        string output = await stdoutTask;
        _ = await stderrTask;
        return Clean(output);
    }

    /// <summary>whisper-cli 会把日志和正文都打到 stdout，这里只留正文并清掉无声标记。</summary>
    static string Clean(string raw)
    {
        List<string> kept = new();
        foreach (string line in raw.Split('\n'))
        {
            string text = line.Trim();
            if (text.Length == 0) continue;
            if (text.StartsWith("whisper_", StringComparison.Ordinal)) continue;
            if (text.StartsWith("main:", StringComparison.Ordinal)) continue;
            if (text.StartsWith("system_info", StringComparison.Ordinal)) continue;
            if (text.StartsWith("ggml_", StringComparison.Ordinal)) continue;
            kept.Add(text);
        }
        string joined = string.Join(" ", kept).Trim();
        foreach (string junk in new[] { "[BLANK_AUDIO]", "(no speech)", "[silence]", "(silence)", "(music)" })
        {
            joined = joined.Replace(junk, "", StringComparison.OrdinalIgnoreCase);
        }
        joined = Regex.Replace(joined, @"\[[\d:.\->\s]+\]", "");
        joined = Regex.Replace(joined, @"\s{2,}", " ").Trim();
        return joined.Length > 500 ? joined.Substring(0, 500) : joined;
    }

    /// <summary>从 CQ 码里取字段值。CQ 码要求把 , 和 ] 转义成 &#44; / &#93;，所以直接按逗号/方括号切是安全的。</summary>
    static string FieldValue(string segment, string name)
    {
        Match match = Regex.Match(segment, name + @"=(?<v>[^,\]]+)", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups["v"].Value.Trim() : "";
    }
}