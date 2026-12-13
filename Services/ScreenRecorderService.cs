using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SnapTrans.Services;

public class AudioDeviceInfo
{
    public string DisplayName { get; set; } = "";
    public string DeviceId { get; set; } = ""; // Prefer DirectShow Alternative name (ASCII-safe!)
    public override string ToString() => DisplayName;
}

public class ScreenRecorderService
{
    private Process? _ffmpegProcess;
    private readonly List<string> _segments = new();
    private readonly List<string> _recentStderr = new();
    private readonly object _stderrLock = new();
    private string? _sessionTempDir;
    private string? _finalSaveDir;
    private Rectangle _pixelBounds;
    private bool _micEnabled;
    private string _micDeviceId = "";

    public bool IsRecording => _ffmpegProcess != null && !_ffmpegProcess.HasExited;
    public bool IsPaused { get; private set; }
    public bool IsActive => IsRecording || IsPaused;
    public bool MicFellBackToMuted { get; private set; }
    public string? CurrentOutputPath { get; private set; }

    public static string? FindFfmpegPath()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "Tools", "ffmpeg.exe"),
            Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.wangscreenshot.app", "Sidecars", "ffmpeg.exe"),
            @"C:\ffmpeg\bin\ffmpeg.exe"
        };
        foreach (var c in candidates)
            if (File.Exists(c)) return c;

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), "ffmpeg.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }

    public static List<AudioDeviceInfo> ListMicrophoneDeviceInfos()
    {
        var devices = new List<AudioDeviceInfo>();
        var ffmpeg = FindFfmpegPath();
        if (ffmpeg == null) return devices;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = "-list_devices true -f dshow -i dummy",
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
                StandardErrorEncoding = Encoding.UTF8
            };
            using var proc = Process.Start(psi);
            if (proc == null) return devices;
            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(3500);

            AudioDeviceInfo? lastAudio = null;
            bool inAudioSection = false;
            foreach (var line in stderr.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Contains("DirectShow audio devices", StringComparison.OrdinalIgnoreCase))
                {
                    inAudioSection = true;
                    continue;
                }
                if (line.Contains("DirectShow video devices", StringComparison.OrdinalIgnoreCase))
                {
                    inAudioSection = false;
                    lastAudio = null;
                    continue;
                }

                if (line.Contains("Alternative name", StringComparison.OrdinalIgnoreCase) && lastAudio != null)
                {
                    var mAlt = Regex.Match(line, "\"([^\"]+)\"");
                    if (mAlt.Success) lastAudio.DeviceId = mAlt.Groups[1].Value.Trim();
                    lastAudio = null;
                    continue;
                }

                if (line.Contains("(audio)", StringComparison.OrdinalIgnoreCase) || inAudioSection)
                {
                    var m = Regex.Match(line, "\"([^\"]+)\"");
                    if (m.Success)
                    {
                        var name = m.Groups[1].Value.Trim();
                        if (!string.IsNullOrWhiteSpace(name) && !devices.Any(d => d.DisplayName == name))
                        {
                            lastAudio = new AudioDeviceInfo { DisplayName = name, DeviceId = name };
                            devices.Add(lastAudio);
                        }
                    }
                }
                else
                {
                    lastAudio = null;
                }
            }
        }
        catch { }
        return devices;
    }

    public static List<string> ListMicrophoneDevices() =>
        ListMicrophoneDeviceInfos().Select(d => d.DisplayName).ToList();

    private static Rectangle ClampToVirtualScreen(Rectangle rect)
    {
        var vs = SystemInformation.VirtualScreen;
        int x = Math.Clamp(rect.X, vs.Left, vs.Right - 16);
        int y = Math.Clamp(rect.Y, vs.Top, vs.Bottom - 16);
        int w = Math.Clamp(rect.Width, 16, vs.Right - x);
        int h = Math.Clamp(rect.Height, 16, vs.Bottom - y);
        // H.264 yuv420p requires even width and height
        w -= w % 2;
        h -= h % 2;
        return new Rectangle(x, y, Math.Max(16, w), Math.Max(16, h));
    }

    public async Task<(bool Started, string Message)> StartRecordingAsync(Rectangle pixelBounds, bool enableMic, string micDisplayName, string saveDir)
    {
        if (IsActive) return (false, "当前正在录屏中");

        var ffmpeg = FindFfmpegPath();
        if (ffmpeg == null)
            return (false, "未找到 FFmpeg，请安装 FFmpeg（winget install Gyan.FFmpeg）或将 ffmpeg.exe 放到程序 Tools 目录。");

        _pixelBounds = ClampToVirtualScreen(pixelBounds);
        _micEnabled = enableMic;
        MicFellBackToMuted = false;
        _finalSaveDir = saveDir;
        Directory.CreateDirectory(saveDir);

        // Resolve ASCII-safe Alternative name for reliable Chinese mic capture
        _micDeviceId = "";
        if (enableMic && !string.IsNullOrWhiteSpace(micDisplayName))
        {
            var infos = await Task.Run(ListMicrophoneDeviceInfos);
            var match = infos.FirstOrDefault(d => d.DisplayName.Equals(micDisplayName, StringComparison.OrdinalIgnoreCase))
                        ?? infos.FirstOrDefault();
            _micDeviceId = match?.DeviceId ?? micDisplayName;
        }

        _segments.Clear();
        _sessionTempDir = Path.Combine(Path.GetTempPath(), "LycheeTrans_Rec_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_sessionTempDir);
        IsPaused = false;

        var res = await StartNextSegmentAsync(ffmpeg);
        if (!res.Started && _micEnabled)
        {
            // Automatic fallback to video-only if microphone is unavailable/busy
            _micEnabled = false;
            _micDeviceId = "";
            MicFellBackToMuted = true;
            _segments.Clear();
            var fallback = await StartNextSegmentAsync(ffmpeg);
            if (fallback.Started) return fallback;
        }
        return res;
    }

    private async Task<(bool Started, string Message)> StartNextSegmentAsync(string ffmpeg)
    {
        var segPath = Path.Combine(_sessionTempDir!, $"seg_{_segments.Count:D3}.mp4");
        lock (_stderrLock) _recentStderr.Clear();

        int x = _pixelBounds.X;
        int y = _pixelBounds.Y;
        int w = _pixelBounds.Width;
        int h = _pixelBounds.Height;

        var args = new StringBuilder();
        args.Append($"-y -thread_queue_size 1024 -f gdigrab -framerate 30 -offset_x {x} -offset_y {y} -video_size {w}x{h} -i desktop ");

        if (_micEnabled && !string.IsNullOrWhiteSpace(_micDeviceId))
        {
            args.Append($"-thread_queue_size 1024 -rtbufsize 128M -f dshow -i audio=\"{_micDeviceId}\" ");
            args.Append("-c:v libx264 -preset ultrafast -crf 22 -pix_fmt yuv420p -c:a aac -b:a 128k -ar 48000 ");
        }
        else
        {
            args.Append("-c:v libx264 -preset ultrafast -crf 22 -pix_fmt yuv420p ");
        }
        args.Append($"-movflags +faststart \"{segPath}\"");

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = args.ToString(),
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
                StandardErrorEncoding = Encoding.UTF8
            };
            var proc = Process.Start(psi);
            if (proc == null) return (false, "无法启动 FFmpeg 进程");

            proc.ErrorDataReceived += (_, e) =>
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                lock (_stderrLock)
                {
                    _recentStderr.Add(e.Data);
                    if (_recentStderr.Count > 25) _recentStderr.RemoveAt(0);
                }
            };
            proc.OutputDataReceived += (_, _) => { };
            proc.BeginErrorReadLine();
            proc.BeginOutputReadLine();

            // Verify FFmpeg stays alive past initialization (catches invalid device / busy mic immediately!)
            await Task.Delay(350);
            if (proc.HasExited)
            {
                string errDetail;
                lock (_stderrLock) errDetail = string.Join("\n", _recentStderr.TakeLast(4));
                proc.Dispose();
                return (false, $"FFmpeg 启动后立即退出：{errDetail}");
            }

            _ffmpegProcess = proc;
            _segments.Add(segPath);
            IsPaused = false;
            return (true, segPath);
        }
        catch (Exception ex)
        {
            return (false, $"启动录屏失败：{ex.Message}");
        }
    }

    public async Task<bool> PauseAsync()
    {
        if (!IsRecording) return false;
        await StopCurrentSegmentProcessAsync();
        IsPaused = true;
        return true;
    }

    public async Task<bool> ResumeAsync()
    {
        if (!IsPaused) return false;
        var ffmpeg = FindFfmpegPath();
        if (ffmpeg == null) return false;
        var (ok, _) = await StartNextSegmentAsync(ffmpeg);
        return ok;
    }

    public async Task DiscardAsync()
    {
        await StopCurrentSegmentProcessAsync();
        IsPaused = false;
        CleanupTemp();
    }

    public async Task<string?> StopAndSaveAsync()
    {
        await StopCurrentSegmentProcessAsync();
        IsPaused = false;

        var validSegments = _segments.Where(f => File.Exists(f) && new FileInfo(f).Length > 1024).ToList();
        if (validSegments.Count == 0)
        {
            CleanupTemp();
            return null;
        }

        var saveDir = string.IsNullOrWhiteSpace(_finalSaveDir) ? SettingsService.DefaultRecordDir : _finalSaveDir!;
        Directory.CreateDirectory(saveDir);
        var finalOut = Path.Combine(saveDir, $"Record_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");
        CurrentOutputPath = finalOut;

        try
        {
            if (validSegments.Count == 1)
            {
                File.Move(validSegments[0], finalOut, overwrite: true);
            }
            else
            {
                // CRITICAL: Use UTF-8 WITHOUT BOM! FFmpeg concat demuxer fails with "unknown keyword '﻿file'" if BOM is present!
                var listFile = Path.Combine(_sessionTempDir!, "concat.txt");
                var lines = validSegments.Select(s => $"file '{s.Replace("\\", "/").Replace("'", "'\\''")}'");
                File.WriteAllLines(listFile, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                var ffmpeg = FindFfmpegPath();
                if (ffmpeg != null)
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = ffmpeg,
                        Arguments = $"-y -f concat -safe 0 -i \"{listFile}\" -c copy -movflags +faststart \"{finalOut}\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true,
                        RedirectStandardOutput = true
                    };
                    using var p = Process.Start(psi);
                    if (p != null)
                    {
                        var errDrain = p.StandardError.ReadToEndAsync();
                        var outDrain = p.StandardOutput.ReadToEndAsync();
                        await Task.Run(() => p.WaitForExit(20000));
                        try { await Task.WhenAll(errDrain, outDrain); } catch { }
                    }
                }
            }
        }
        finally
        {
            CleanupTemp();
        }

        return File.Exists(finalOut) && new FileInfo(finalOut).Length > 1024 ? finalOut : null;
    }

    private async Task StopCurrentSegmentProcessAsync()
    {
        var proc = _ffmpegProcess;
        _ffmpegProcess = null;
        if (proc == null) return;

        try
        {
            if (!proc.HasExited)
            {
                await proc.StandardInput.WriteLineAsync("q");
                await proc.StandardInput.FlushAsync();
                bool exited = await Task.Run(() => proc.WaitForExit(5000));
                if (!exited && !proc.HasExited) proc.Kill(true);
            }
        }
        catch
        {
            try { if (!proc.HasExited) proc.Kill(true); } catch { }
        }
        finally
        {
            proc.Dispose();
        }
    }

    private void CleanupTemp()
    {
        try
        {
            if (!string.IsNullOrEmpty(_sessionTempDir) && Directory.Exists(_sessionTempDir))
                Directory.Delete(_sessionTempDir, true);
        }
        catch { }
        _segments.Clear();
    }
}
