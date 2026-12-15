using System.Diagnostics;

namespace MagicMatch.Android;

/// <summary>Stops a run on something the bot must not get past on its own (the reason says what, with a screenshot path when there is one).</summary>
public class DeviceStopException(string message) : Exception(message);

/// <summary>The Android device (emulator), driven through adb: screen dumps, taps and drags. Nothing else.</summary>
public interface IDevice
{
    Task<string> DumpAsync(CancellationToken ct);
    Task TapAsync(int x, int y, CancellationToken ct);

    /// <summary>A finger drag that pauses before lifting, so the list stops where the finger stops (no fling).</summary>
    Task DragAsync(int x1, int y1, int x2, int y2, CancellationToken ct);

    Task BackAsync(CancellationToken ct);
    Task<string> ShellAsync(string command, CancellationToken ct);
    Task ScreenshotAsync(string path, CancellationToken ct);
}

public sealed class Adb(string executable, string? serial) : IDevice
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(30);

    public async Task<string> DumpAsync(CancellationToken ct)
    {
        // uiautomator refuses while the screen is animating ("could not get idle state"): retry briefly.
        for (var attempt = 1; ; attempt++)
        {
            var output = await RunTextAsync(["exec-out", "uiautomator dump /dev/tty"], ct);
            var end = output.LastIndexOf("</hierarchy>", StringComparison.Ordinal);
            var start = output.IndexOf("<?xml", StringComparison.Ordinal);
            if (start >= 0 && end > start)
                return output[start..(end + "</hierarchy>".Length)];
            if (attempt >= 4)
                throw new DeviceStopException($"Could not read the screen (uiautomator): {output.Trim()}");
            await Task.Delay(800, ct);
        }
    }

    public Task TapAsync(int x, int y, CancellationToken ct) => ShellAsync($"input tap {x} {y}", ct);

    public Task DragAsync(int x1, int y1, int x2, int y2, CancellationToken ct)
    {
        const int steps = 6;
        var cmd = $"input motionevent DOWN {x1} {y1}";
        for (var i = 1; i <= steps; i++)
            cmd += $"; input motionevent MOVE {x1 + (x2 - x1) * i / steps} {y1 + (y2 - y1) * i / steps}";
        cmd += $"; sleep 0.3; input motionevent MOVE {x2} {y2}; input motionevent UP {x2} {y2}";
        return ShellAsync(cmd, ct);
    }

    public Task BackAsync(CancellationToken ct) => ShellAsync("input keyevent KEYCODE_BACK", ct);

    public Task<string> ShellAsync(string command, CancellationToken ct) => RunTextAsync(["shell", command], ct);

    public async Task ScreenshotAsync(string path, CancellationToken ct)
    {
        using var process = Start(["exec-out", "screencap -p"]);
        await using (var file = File.Create(path))
            await process.StandardOutput.BaseStream.CopyToAsync(file, ct);
        await process.WaitForExitAsync(ct);
    }

    private async Task<string> RunTextAsync(string[] args, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(CommandTimeout);
        using var process = Start(args);
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            throw new DeviceStopException($"adb did not answer in {CommandTimeout.TotalSeconds:F0}s ({string.Join(' ', args)}).");
        }

        var output = await stdout;
        if (process.ExitCode != 0)
            throw new DeviceStopException($"adb failed ({string.Join(' ', args)}): {(await stderr).Trim()} {output.Trim()}".Trim());
        return output;
    }

    private Process Start(string[] args)
    {
        var info = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (!string.IsNullOrEmpty(serial))
        {
            info.ArgumentList.Add("-s");
            info.ArgumentList.Add(serial);
        }
        foreach (var a in args) info.ArgumentList.Add(a);
        return Process.Start(info) ?? throw new DeviceStopException($"Could not start {executable}.");
    }
}
