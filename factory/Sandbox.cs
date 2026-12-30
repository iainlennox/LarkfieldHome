using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Larkfield.Factory;

public record Result(int Code, string Output, bool TimedOut = false) { public bool Ok => Code == 0 && !TimedOut; }

public static class Shell
{
    public static async Task<Result> RunAsync(string file, IEnumerable<string> arguments, string? folder = null, TimeSpan? limit = null,
        string? log = null, IDictionary<string, string>? environment = null, Func<Task>? onTimeout = null)
    {
        var start = new ProcessStartInfo(file, arguments) { WorkingDirectory = folder ?? "", RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var (name, value) in environment ?? new Dictionary<string, string>()) start.Environment[name] = value;
        using var process = Process.Start(start)!;
        var text = new StringBuilder();
        await using var writer = log is null ? null : new StreamWriter(log) { AutoFlush = true };
        void Add(string? line) { if (line is null) return; lock (text) { text.AppendLine(line); writer?.WriteLine(line); } }
        process.OutputDataReceived += (_, e) => Add(e.Data);
        process.ErrorDataReceived += (_, e) => Add(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var timeout = new CancellationTokenSource(limit ?? TimeSpan.FromMinutes(5));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (onTimeout is not null) await onTimeout();
            process.Kill(true);
            await process.WaitForExitAsync();
            return new(-1, text.ToString(), true);
        }
        return new(process.ExitCode, text.ToString());
    }
}

/// <summary>Runs commands on generated code. No network, no credentials, no capabilities, and the git folder is read-only.</summary>
public class Sandbox(string image, string work)
{
    public static List<string> Arguments(string image, string name, string work, bool readOnlySource, IEnumerable<(string Host, string Inside, bool Write)> mounts, IEnumerable<string> command)
    {
        List<string> a = ["run", "--rm", "--init", "--name", name, "--network", "none", "--userns", "keep-id", "--cap-drop", "all", "--security-opt", "no-new-privileges",
            "--memory", "5g", "--pids-limit", "1024", "--cpus", "6", "-w", "/work", "-v", $"{work}:/work:{(readOnlySource ? "ro" : "rw")}"];
        if (!readOnlySource) a.AddRange(["-v", $"{work}/.git:/work/.git:ro"]);
        foreach (var m in mounts) a.AddRange(["-v", $"{m.Host}:{m.Inside}:{(m.Write ? "rw" : "ro")}"]);
        a.Add(image);
        a.AddRange(command);
        return a;
    }

    public async Task<Result> RunAsync(IEnumerable<string> command, TimeSpan limit, string? log = null, bool readOnlySource = false, params (string, string, bool)[] mounts)
    {
        var name = "larkfield-" + Guid.NewGuid().ToString("n")[..12];
        return await Shell.RunAsync("podman", Arguments(image, name, work, readOnlySource, mounts, command), limit: limit, log: log,
            onTimeout: () => Shell.RunAsync("podman", ["rm", "-f", "-t", "0", name]));
    }

    /// <summary>Starts the application in the sandbox and makes it available on a local port, through a socket file.</summary>
    public async Task<RunningApp> StartAppAsync(string modelFolder, string log)
    {
        var folder = Directory.CreateTempSubdirectory("larkfield-app-").FullName;
        var name = "larkfield-" + Guid.NewGuid().ToString("n")[..12];
        // Built in a copy, so nothing is left behind in the working folder
        // The application's model is whatever the checks provide. If they provide nothing, it's unavailable
        var command = "socat TCP-LISTEN:8080,fork,reuseaddr,bind=127.0.0.1 UNIX-CONNECT:/run/model/model.sock & cp -r /work /tmp/app && cd /tmp/app && exec dotnet run --project src/Larkfield.Web --no-launch-profile --urls http://unix:/run/app/app.sock";
        var args = Arguments(image, name, work, true, [(folder, "/run/app", true), (modelFolder, "/run/model", true)], ["sh", "-c", command]);
        args.InsertRange(1, ["-e", "ASPNETCORE_ENVIRONMENT=Development", "-e", "Assistant__Endpoint=http://127.0.0.1:8080/v1", "-e", "Assistant__Model=checks"]);
        var running = Shell.RunAsync("podman", args, limit: TimeSpan.FromMinutes(20), log: log);
        var app = new RunningApp(name, folder, running);
        for (var i = 0; i < 240 && !running.IsCompleted; i++)
        {
            if (await app.RespondsAsync()) return app;
            await Task.Delay(500);
        }
        await app.DisposeAsync();
        throw new InvalidOperationException($"The application didn't start. See {log}");
    }
}

public sealed class TemporaryFolder(string prefix) : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory(prefix).FullName;
    public void Dispose() => Directory.Delete(Path, true);
}

public sealed class RunningApp : IAsyncDisposable
{
    private readonly string name, folder;
    private readonly Task<Result> running;
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    public string Url { get; }

    public RunningApp(string name, string folder, Task<Result> running)
    {
        (this.name, this.folder, this.running) = (name, folder, running);
        listener.Start();
        Url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        _ = Task.Run(async () => { try { while (true) _ = ForwardAsync(await listener.AcceptTcpClientAsync()); } catch (Exception e) when (e is SocketException or ObjectDisposedException) { } });
    }

    private async Task ForwardAsync(TcpClient client)
    {
        try
        {
            using (client)
            using (var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(Path.Combine(folder, "app.sock")));
                await using var inside = new NetworkStream(socket);
                var outside = client.GetStream();
                await Task.WhenAny(outside.CopyToAsync(inside), inside.CopyToAsync(outside));
            }
        }
        catch (Exception e) when (e is IOException or SocketException) { }
    }

    public async Task<bool> RespondsAsync()
    {
        if (!File.Exists(Path.Combine(folder, "app.sock"))) return false;
        try { using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) }; return (await http.GetAsync(Url + "/sign-in")).IsSuccessStatusCode; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }

    public async ValueTask DisposeAsync()
    {
        listener.Stop();
        await Shell.RunAsync("podman", ["rm", "-f", "-t", "1", name]);
        await running;
        Directory.Delete(folder, true);
    }
}
