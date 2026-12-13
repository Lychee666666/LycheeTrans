using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace SnapTrans.Services;

public class ScreenRecorderService
{
    private Process? _ffmpegProcess;
    public bool IsRecording => _ffmpegProcess != null && !_ffmpegProcess.HasExited;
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
        {
            if (File.Exists(c)) return c;
        }

        // Check PATH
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

    public static List<string> ListMicrophoneDevices()
    {
        var devices = new List<string>();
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
            proc.WaitForExit(3000);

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
                    continue;
                }

                // FFmpeg 5+ prints "(audio)" on the same line, older prints under "DirectShow audio devices"
                if (line.Contains("(audio)", StringComparison.OrdinalIgnoreCase) || inAudioSection)
                {
                    if (line.Contains("Alternative name", StringComparison.OrdinalIgnoreCase)) continue;
                    var m = Regex.Match(line, "\"([^\"]+)\"");
                    if (m.Success)
                    {
                        var name = m.Groups[1].Value.Trim();
                        if (!string.IsNullOrWhiteSpace(name) && !devices.Contains(name))
                            devices.Add(name);
                    }
                }
            }
        }
        catch { }
        return devices;
    }

    public (bool Started, string Message) StartRecording(Rectangle pixelBounds, bool enableMic, string micDevice, string saveDir)
    {
        if (IsRecording) return (false, "当前正在录屏中");

        var ffmpeg = FindFfmpegPath();
        if (ffmpeg == null)
            return (false, "未找到 FFmpeg，请安装 FFmpeg（winget install Gyan.FFmpeg）或将 ffmpeg.exe 放到程序 Tools 目录。");

        Directory.CreateDirectory(saveDir);
        var outFile = Path.Combine(saveDir, $"Record_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");
        CurrentOutputPath = outFile;

        // H.264 yuv420p requires even width and height
        int x = pixelBounds.X;
        int y = pixelBounds.Y;
        int w = Math.Max(16, pixelBounds.Width - (pixelBounds.Width % 2));
        int h = Math.Max(16, pixelBounds.Height - (pixelBounds.Height % 2));

        var args = new StringBuilder();
        args.Append($"-y -f gdigrab -framerate 30 -offset_x {x} -offset_y {y} -video_size {w}x{h} -i desktop ");

        if (enableMic && !string.IsNullOrWhiteSpace(micDevice))
        {
            args.Append($"-f dshow -i audio=\"{micDevice}\" ");
            args.Append("-c:v libx264 -preset ultrafast -crf 23 -pix_fmt yuv420p -c:a aac -b:a 128k ");
        }
        else
        {
            args.Append("-c:v libx264 -preset ultrafast -crf 23 -pix_fmt yuv420p ");
        }

        args.Append($"\"{outFile}\"");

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
                CreateNoWindow = true
            };
            _ffmpegProcess = Process.Start(psi);
            if (_ffmpegProcess == null) return (false, "无法启动 FFmpeg 进程");

            // Drain stderr asynchronously so FFmpeg never blocks on buffer full
            _ffmpegProcess.BeginErrorReadLine();
            _ffmpegProcess.BeginOutputReadLine();

            return (true, outFile);
        }
        catch (Exception ex)
        {
            return (false, $"启动录屏失败：{ex.Message}");
        }
    }

    public async Task<string?> StopRecordingAsync()
    {
        var proc = _ffmpegProcess;
        var outPath = CurrentOutputPath;
        _ffmpegProcess = null;

        if (proc != null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    await proc.StandardInput.WriteLineAsync("q");
                    await proc.StandardInput.FlushAsync();
                    bool exited = await Task.Run(() => proc.WaitForExit(5000));
                    if (!exited && !proc.HasExited)
                    {
                        proc.Kill(true);
                    }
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
        return outPath;
    }
}
