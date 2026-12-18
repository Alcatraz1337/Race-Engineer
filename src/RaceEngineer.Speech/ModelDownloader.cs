using System.Diagnostics;
using RaceEngineer.Core;

namespace RaceEngineer.Speech;

/// <summary>Downloads the Kokoro model into %LOCALAPPDATA%\RaceEngineer\models (one-time, ~150 MB).</summary>
public static class ModelDownloader
{
    public const string KokoroUrl =
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/kokoro-int8-multi-lang-v1_1.tar.bz2";

    public static bool KokoroInstalled(SpeechSettings s) =>
        File.Exists(Path.Combine(KokoroSpeaker.ResolveModelDir(s), "voices.bin"));

    public static async Task DownloadKokoroAsync(Action<string> progress, CancellationToken ct = default)
    {
        var dir = AppPaths.Models;
        var archive = Path.Combine(dir, "kokoro-download.tar.bz2");
        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) })
        using (var resp = await http.GetAsync(KokoroUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(archive);
            var buf = new byte[1 << 16];
            long done = 0, lastReport = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (done - lastReport > 10_000_000)
                {
                    lastReport = done;
                    progress(total is { } t ? $"{done * 100 / t}% ({done / 1_000_000} MB)" : $"{done / 1_000_000} MB");
                }
            }
        }

        progress("Extracting…");
        // Windows 10+ ships bsdtar, which handles .tar.bz2.
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe"), $"-xjf \"{archive}\" -C \"{dir}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        var err = await p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        File.Delete(archive);
        if (p.ExitCode != 0)
            throw new IOException($"tar failed ({p.ExitCode}): {err}");
        progress($"Installed to {Path.Combine(dir, KokoroSpeaker.DefaultModelFolder)}");
    }
}
