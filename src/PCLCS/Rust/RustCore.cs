#nullable disable
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace PCLCS.Rust;

/// <summary>JSON read into plain .NET values (dictionaries, arrays, strings, numbers), so the Rust
/// code can walk Mojang's files with short helpers.</summary>
public static class RustJson {

    public static object Parse(string text) => Plain(JToken.Parse(text));
    public static string Write(object value, bool indented = true) => JsonConvert.SerializeObject(value, indented ? Formatting.Indented : Formatting.None);

    private static object Plain(JToken token) {
        switch (token.Type) {
            case JTokenType.Object:
                var d = new Dictionary<string, object>();
                foreach (var p in (JObject) token) d[p.Key] = Plain(p.Value);
                return d;
            case JTokenType.Array: return ((JArray) token).Select(Plain).ToArray();
            case JTokenType.Integer: return token.Value<long>();
            case JTokenType.Float: return token.Value<double>();
            case JTokenType.Boolean: return token.Value<bool>();
            case JTokenType.Null: case JTokenType.Undefined: return null;
            default: return token.ToString();
        }
    }

    public static Dictionary<string, object> Obj(object o) => o as Dictionary<string, object>;
    public static object[] Arr(object o) => o as object[];

    public static object Get(object o, params string[] path) {
        foreach (var key in path) {
            var d = Obj(o);
            if (d == null || !d.TryGetValue(key, out o)) return null;
        }
        return o;
    }

    public static string Str(object o, params string[] path) => Get(o, path) as string;

    public static long Long(object o, params string[] path) {
        var v = Get(o, path);
        if (v == null) return 0;
        try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); } catch { return 0; }
    }

    public static bool Bool(object o, params string[] path) => Get(o, path) is bool b && b;
}

/// <summary>Where the Rust line keeps its files: everything next to the launcher's EXE.</summary>
public static class RustPaths {

    public static string ExeDir => AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');

    /// <summary>The game data folder: .minecraft-rust beside the EXE (PCL_RUST_DATA overrides it).</summary>
    public static string Data {
        get {
            var env = Environment.GetEnvironmentVariable("PCL_RUST_DATA");
            return string.IsNullOrWhiteSpace(env) ? Path.Combine(ExeDir, ".minecraft-rust") : Path.GetFullPath(env);
        }
    }
    /// <summary>Mojang's files in the official launcher's layout: versions, libraries, assets, runtime.</summary>
    public static string Minecraft => Path.Combine(Data, "minecraft");
    public static string ServerJar(string version) => Path.Combine(Minecraft, "server-jars", version, "server.jar");
    /// <summary>What horizon-prepare makes from them, read by the Rust client.</summary>
    public static string Resources(string version) => Path.Combine(Data, "resources", version);
    public static string Instances => Path.Combine(Data, "instances");
    public static string ConfigFile => Path.Combine(Data, "rust-settings.json");
}

/// <summary>Settings of the Rust line, separate from PCL's own (one JSON file in the data folder).</summary>
public sealed class RustConfig {

    public static RustConfig Current { get; private set; } = Load();

    public string PlayerName = "";
    public string LastInstance = "";
    /// <summary>0 default (1280x720), 1 custom, 2 fullscreen.</summary>
    public int WindowMode;
    public int WindowWidth = 1280;
    public int WindowHeight = 720;
    /// <summary>0 keep, 1 minimise, 2 hide and show again when the game exits.</summary>
    public int Visibility = 1;
    /// <summary>0 high, 1 normal, 2 low.</summary>
    public int Priority = 1;
    public int Threads = 32;
    /// <summary>The Rust source folder (with research-lock.json); empty: found automatically.</summary>
    public string SourceRoot = "";
    /// <summary>cargo.exe; empty: found automatically.</summary>
    public string CargoPath = "";

    public static RustConfig Load() {
        var c = new RustConfig();
        try {
            if (File.Exists(RustPaths.ConfigFile)) {
                JsonConvert.PopulateObject(File.ReadAllText(RustPaths.ConfigFile), c);
            }
        } catch (Exception e) {
            RustLog.Write("读取 Rust 设置失败：" + e.Message);
        }
        c.WindowWidth = Math.Max(640, Math.Min(7680, c.WindowWidth));
        c.WindowHeight = Math.Max(360, Math.Min(4320, c.WindowHeight));
        c.Threads = Math.Max(1, Math.Min(256, c.Threads));
        return c;
    }

    public void Save() {
        try {
            Directory.CreateDirectory(RustPaths.Data);
            var temp = RustPaths.ConfigFile + ".tmp";
            File.WriteAllText(temp, RustJson.Write(this));
            if (File.Exists(RustPaths.ConfigFile)) File.Delete(RustPaths.ConfigFile);
            File.Move(temp, RustPaths.ConfigFile);
        } catch (Exception e) {
            RustLog.Write("保存 Rust 设置失败：" + e.Message);
        }
    }
}

/// <summary>Log lines go to PCL's own log through <see cref="Sink"/>.</summary>
public static class RustLog {
    public static Action<string> Sink;
    public static void Write(string line) { try { Sink?.Invoke("[Rust] " + line); } catch { } }
}

public static class RustText {
    public static string Size(long bytes) {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024).ToString("0.0") + " MB";
        return (bytes / 1024.0 / 1024 / 1024).ToString("0.00") + " GB";
    }

    public static string Ago(DateTime time) {
        var span = DateTime.Now - time;
        if (span.TotalMinutes < 1) return "刚刚";
        if (span.TotalHours < 1) return (int) span.TotalMinutes + " 分钟前";
        if (span.TotalDays < 1) return (int) span.TotalHours + " 小时前";
        if (span.TotalDays < 30) return (int) span.TotalDays + " 天前";
        return time.ToString("yyyy/MM/dd");
    }

    public static string FirstLine(string s) => (s ?? "").Split('\n')[0].Trim();

    public static bool ValidFileName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim() == name && name != "." && name != ".." &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.Length <= 64;
}

/// <summary>Progress of one background job. PCL shows it through a loader in its task manager.</summary>
public sealed class RustProgress {
    private readonly List<string> log = new();

    public RustProgress(CancellationToken token) { Token = token; }

    public CancellationToken Token { get; }
    /// <summary>Current step, shown under the task.</summary>
    private volatile string status = "准备中";
    public string Status { get => status; set => status = value; }
    /// <summary>0..1, or negative while the length is unknown.</summary>
    public double Progress = -1;

    public void Log(string line) {
        lock (log) {
            log.Add(line);
            if (log.Count > 4000) log.RemoveRange(0, 1000);
        }
        RustLog.Write(line);
    }

    public string[] LogLines() { lock (log) return log.ToArray(); }
}

/// <summary>Runs command-line tools, streaming their lines.</summary>
public static class RustProc {

    public sealed class Result {
        public int ExitCode;
        public string Output = "";
        public string Error = "";
    }

    public static string Quote(string arg) {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '"']) < 0) return arg;
        var sb = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in arg) {
            if (c == '\\') { slashes++; continue; }
            if (c == '"') { sb.Append('\\', slashes * 2 + 1); slashes = 0; sb.Append('"'); continue; }
            sb.Append('\\', slashes); slashes = 0; sb.Append(c);
        }
        sb.Append('\\', slashes * 2).Append('"');
        return sb.ToString();
    }

    /// <summary>A hidden process with redirected output; a null value in <paramref name="env"/> removes the variable.</summary>
    public static ProcessStartInfo Info(string program, string workingDir, IEnumerable<string> args, IDictionary<string, string> env = null) {
        var info = new ProcessStartInfo(program, string.Join(" ", args.Select(Quote))) {
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (env != null)
            foreach (var kv in env) {
                if (kv.Value == null) info.EnvironmentVariables.Remove(kv.Key);
                else info.EnvironmentVariables[kv.Key] = kv.Value;
            }
        return info;
    }

    /// <summary>Runs to the end; each line goes to <paramref name="onLine"/>. Cancelling kills the tree.</summary>
    public static Task<Result> Run(ProcessStartInfo info, Action<string, bool> onLine, CancellationToken token, int keepChars = 64 * 1024) {
        var result = new Result();
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var done = new TaskCompletionSource<Result>();
        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        int open = 2;
        void Finish() {
            if (Interlocked.Decrement(ref open) > 0) return;
            // Not WaitForExit(): on .NET Framework it also waits for the output readers to reach EOF, and this
            // runs inside the last reader's EOF callback, so it would wait on itself forever.
            process.WaitForExit(int.MaxValue);
            result.ExitCode = process.ExitCode;
            result.Output = stdout.ToString();
            result.Error = stderr.ToString();
            process.Dispose();
            if (token.IsCancellationRequested) done.TrySetCanceled();
            else done.TrySetResult(result);
        }
        void Keep(StringBuilder sb, string line) {
            lock (sb) {
                sb.AppendLine(line);
                if (sb.Length > keepChars) sb.Remove(0, sb.Length - keepChars);
            }
        }
        process.OutputDataReceived += (s, e) => {
            if (e.Data == null) { Finish(); return; }
            Keep(stdout, e.Data);
            onLine?.Invoke(e.Data, false);
        };
        process.ErrorDataReceived += (s, e) => {
            if (e.Data == null) { Finish(); return; }
            Keep(stderr, e.Data);
            onLine?.Invoke(e.Data, true);
        };
        if (!process.Start()) throw new InvalidOperationException("无法运行 " + Path.GetFileName(info.FileName));
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        token.Register(() => KillTree(process));
        return done.Task;
    }

    public static void KillTree(Process process) {
        try {
            if (process.HasExited) return;
            using var kill = Process.Start(new ProcessStartInfo("taskkill", "/T /F /PID " + process.Id) { CreateNoWindow = true, UseShellExecute = false });
            kill?.WaitForExit(5000);
        } catch { }
    }

    public static void OpenFolder(string path) {
        try {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", Quote(path)) { UseShellExecute = true });
        } catch (Exception e) { RustLog.Write("打开文件夹失败：" + e.Message); }
    }

    public static void OpenFile(string path) {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception e) { RustLog.Write("打开文件失败：" + e.Message); }
    }
}

public sealed class RustFileJob {
    public string Url;
    public string Path;
    public string Sha1;
    public string Sha512;
    public long Size;
}

/// <summary>Downloads with checksums: each file goes to .part, is checked, then moved in.</summary>
public static class RustDownloader {
    private static readonly HttpClient Http;

    static RustDownloader() {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 256);
        Http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate }) {
            Timeout = TimeSpan.FromMinutes(10),
        };
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("PCL-YYH/2.14");
    }

    public static async Task<string> GetString(string url, CancellationToken token) {
        using var response = await Http.GetAsync(url, token);
        response.EnsureSuccessStatusCode();
        return Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync());
    }

    public static async Task<byte[]> GetBytes(string url, CancellationToken token) {
        using var response = await Http.GetAsync(url, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync();
    }

    public static string Sha1(byte[] data) { using var h = SHA1.Create(); return Hex(h.ComputeHash(data)); }
    public static string Sha1File(string path) { using var h = SHA1.Create(); using var f = File.OpenRead(path); return Hex(h.ComputeHash(f)); }
    public static string Sha512File(string path) { using var h = SHA512.Create(); using var f = File.OpenRead(path); return Hex(h.ComputeHash(f)); }
    private static string Hex(byte[] bytes) => string.Concat(bytes.Select(b => b.ToString("x2")));

    /// <summary>True when the file is there with the expected size and checksum.</summary>
    public static bool IsWhole(RustFileJob job) {
        try {
            var info = new FileInfo(job.Path);
            if (!info.Exists) return false;
            if (job.Size > 0 && info.Length != job.Size) return false;
            if (!string.IsNullOrEmpty(job.Sha1)) return Sha1File(job.Path) == job.Sha1.ToLowerInvariant();
            if (!string.IsNullOrEmpty(job.Sha512)) return Sha512File(job.Path) == job.Sha512.ToLowerInvariant();
            return job.Size > 0 || info.Length > 0;
        } catch { return false; }
    }

    /// <summary>Downloads every missing or broken file with <paramref name="threads"/> workers.</summary>
    public static async Task Run(IList<RustFileJob> jobs, int threads, RustProgress task, string what) {
        var token = task.Token;
        task.Status = "正在校验已有" + what;
        var missing = new List<RustFileJob>();
        await Task.Run(() => {
            Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount), CancellationToken = token }, job => {
                if (!IsWhole(job)) lock (missing) missing.Add(job);
            });
        }, token);
        if (missing.Count == 0) { task.Log(what + "：全部已存在（" + jobs.Count + " 个文件）"); return; }

        long total = missing.Sum(j => Math.Max(j.Size, 1));
        long done = 0;
        int finished = 0;
        task.Log(what + "：需要下载 " + missing.Count + " 个文件，共 " + RustText.Size(total));
        var queue = new Queue<RustFileJob>(missing.OrderByDescending(j => j.Size));
        Exception failure = null;
        var workers = Enumerable.Range(0, Math.Max(1, Math.Min(threads, missing.Count))).Select(async _ => {
            while (true) {
                RustFileJob job;
                lock (queue) {
                    if (queue.Count == 0 || failure != null) return;
                    job = queue.Dequeue();
                }
                try {
                    await One(job, token, n => Interlocked.Add(ref done, n));
                } catch (OperationCanceledException) { throw; } catch (Exception e) {
                    failure ??= new IOException("下载失败：" + job.Url + "\n" + e.Message, e);
                    return;
                }
                int count = Interlocked.Increment(ref finished);
                task.Progress = Math.Min(1, (double) Interlocked.Read(ref done) / total);
                task.Status = "正在下载" + what + "（" + count + "/" + missing.Count + "，" + RustText.Size(Interlocked.Read(ref done)) + " / " + RustText.Size(total) + "）";
            }
        }).ToList();
        await Task.WhenAll(workers);
        token.ThrowIfCancellationRequested();
        if (failure != null) throw failure;
    }

    /// <summary>One file: up to three tries, written to .part first and checked before it is moved in.</summary>
    public static async Task One(RustFileJob job, CancellationToken token, Action<long> progress = null) {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(job.Path));
        var part = job.Path + ".part";
        for (int attempt = 1; ; attempt++) {
            long counted = 0;
            try {
                using (var response = await Http.GetAsync(job.Url, HttpCompletionOption.ResponseHeadersRead, token)) {
                    response.EnsureSuccessStatusCode();
                    using var input = await response.Content.ReadAsStreamAsync();
                    using var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                    var buffer = new byte[81920];
                    int read;
                    while ((read = await input.ReadAsync(buffer, 0, buffer.Length, token)) > 0) {
                        await output.WriteAsync(buffer, 0, read, token);
                        counted += read;
                        progress?.Invoke(read);
                    }
                }
                var check = new RustFileJob { Path = part, Sha1 = job.Sha1, Sha512 = job.Sha512, Size = job.Size };
                if (!IsWhole(check)) throw new InvalidDataException("校验失败");
                if (File.Exists(job.Path)) File.Delete(job.Path);
                File.Move(part, job.Path);
                return;
            } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                TryDelete(part);
                throw;
            } catch (Exception) when (attempt < 3) {
                progress?.Invoke(-counted);
                TryDelete(part);
                await Task.Delay(800 * attempt, token);
            }
        }
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch { } }
}
