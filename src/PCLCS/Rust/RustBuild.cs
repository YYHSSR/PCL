#nullable disable
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PCLCS.Rust;

/// <summary>The Rust client: its source folder (with research-lock.json, which pins the Minecraft
/// version it was written against) and the two programs built from it.</summary>
public sealed class RustBuild {

    public string Root;
    public string BinDir;
    public string Version = "26.3";
    public int JavaMajor = 25;
    public string ManifestSha1 = "";
    public List<string> AcceptedManifestSha1 = new();
    public string ClientSha1 = "";
    public string ServerSha1 = "";
    public bool IsCheckout;

    public string Client => BinDir == null ? null : Path.Combine(BinDir, "horizon-client.exe");
    public string Preparer => BinDir == null ? null : Path.Combine(BinDir, "horizon-prepare.exe");
    public bool HasBinaries => BinDir != null && File.Exists(Client) && File.Exists(Preparer);
    public string Resources => RustPaths.Resources(Version);
    private string LockRoot => BinDir != null && File.Exists(Path.Combine(BinDir, "research-lock.json")) ? BinDir : Root;
    public string PrepareRoot => LockRoot != Root && IsCheckout &&
        File.ReadAllBytes(Path.Combine(LockRoot, "research-lock.json"))
            .SequenceEqual(File.ReadAllBytes(Path.Combine(Root, "research-lock.json"))) ? Root : LockRoot;

    /// <summary>The options the client accepts (horizon-client --launch-api), read once per binary.</summary>
    public HashSet<string> Options = new();
    private DateTime apiStamp;

    public static RustBuild Current { get; private set; } = new();

    /// <summary>Finds the source: the folder in settings, else a "rust" folder (or the folder itself)
    /// beside the EXE or any folder above it.</summary>
    public static RustBuild Detect() {
        string root = null;
        var configured = RustConfig.Current.SourceRoot;
        if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured)) root = FindRoot(configured);
        root ??= FindRoot(RustPaths.ExeDir);
        root ??= FindRoot(Environment.CurrentDirectory);
        var build = new RustBuild { Root = root };
        if (root != null) {
            build.IsCheckout = File.Exists(Path.Combine(root, "Cargo.toml")) && Directory.Exists(Path.Combine(root, "crates"));
            foreach (var dir in new[] { Path.Combine(root, "runtime"), Path.Combine(root, "runtime.previous"), Path.Combine(root, "target", "fast"), Path.Combine(root, "target", "release"), root, Path.Combine(root, "target", "debug") })
                if (File.Exists(Path.Combine(dir, "horizon-client.exe")) && File.Exists(Path.Combine(dir, "horizon-prepare.exe"))) { build.BinDir = dir; break; }
            if (build.BinDir == null && build.IsCheckout) build.BinDir = Path.Combine(root, "target", "fast");
            build.ReadLock();
        }
        var previous = Current;
        if (previous != null && previous.Client == build.Client && previous.Version == build.Version) {
            build.Options = previous.Options;
            build.apiStamp = previous.apiStamp;
        }
        Current = build;
        return build;
    }

    private static string FindRoot(string start) {
        try {
            var dir = new DirectoryInfo(start);
            while (dir != null) {
                if (File.Exists(Path.Combine(dir.FullName, "research-lock.json"))) return dir.FullName;
                var nested = Path.Combine(dir.FullName, "rust");
                if (File.Exists(Path.Combine(nested, "research-lock.json"))) return nested;
                if (File.Exists(Path.Combine(nested, "runtime", "research-lock.json"))) return Path.Combine(nested, "runtime");
                dir = dir.Parent;
            }
        } catch { }
        return null;
    }

    private void ReadLock() {
        try {
            var lockFile = RustJson.Parse(File.ReadAllText(Path.Combine(LockRoot, "research-lock.json")));
            Version = RustJson.Str(lockFile, "minecraft", "version") ?? Version;
            var java = (int) RustJson.Long(lockFile, "minecraft", "java_major");
            if (java > 0) JavaMajor = java;
            ManifestSha1 = RustJson.Str(lockFile, "minecraft", "manifest_sha1") ?? "";
            ClientSha1 = RustJson.Str(lockFile, "minecraft", "client_sha1") ?? "";
            ServerSha1 = RustJson.Str(lockFile, "minecraft", "server_sha1") ?? "";
            AcceptedManifestSha1 = (RustJson.Arr(RustJson.Get(lockFile, "minecraft", "accepted_manifest_sha1")) ?? []).OfType<string>().ToList();
            if (ManifestSha1.Length > 0 && !AcceptedManifestSha1.Contains(ManifestSha1)) AcceptedManifestSha1.Insert(0, ManifestSha1);
        } catch (Exception e) {
            RustLog.Write("读取 research-lock.json 失败：" + e.Message);
        }
    }

    /// <summary>Asks the client which launch options it takes.</summary>
    public async Task<bool> ReadLaunchApi() {
        if (!HasBinaries) return false;
        var stamp = File.GetLastWriteTimeUtc(Client);
        if (stamp == apiStamp && Options.Count > 0) return true;
        var result = await RustProc.Run(RustProc.Info(Client, BinDir, ["--launch-api"]), null, CancellationToken.None);
        if (result.ExitCode != 0) return false;
        var api = RustJson.Parse(result.Output);
        var mc = RustJson.Str(api, "minecraft");
        if (mc != Version)
            throw new InvalidDataException($"客户端目标版本 {mc ?? "未知"} 与 research-lock.json 的 {Version} 不一致。");
        Options = new HashSet<string>((RustJson.Arr(RustJson.Get(api, "options")) ?? []).Select(o => RustJson.Str(o, "name")).Where(n => n != null));
        apiStamp = stamp;
        return true;
    }

    /// <summary>horizon-prepare --check: true when the resources are complete for this build.</summary>
    public async Task<(bool ok, string detail)> CheckResources() {
        if (!HasBinaries) return (false, "Rust 客户端尚未编译");
        if (!Directory.Exists(Resources)) return (false, "尚未准备");
        string prepareRoot = PrepareRoot;
        var result = await RustProc.Run(RustProc.Info(Preparer, prepareRoot, ["--check", "--root", prepareRoot, "--output", Resources]), null, CancellationToken.None);
        if (result.ExitCode == 0) return (true, "资源完整");
        var detail = (result.Output + "\n" + result.Error).Trim();
        return (false, string.IsNullOrEmpty(detail) ? "资源不完整" : detail);
    }

    public string Describe() {
        if (Root == null) return "未找到 Rust 客户端源码";
        if (!HasBinaries) return IsCheckout ? "源码已找到，尚未编译" : "目录中缺少 horizon-client.exe";
        return "Minecraft " + Version + " · 编译于 " + File.GetLastWriteTime(Client).ToString("MM/dd HH:mm");
    }
}

/// <summary>Builds the client and the preparer from the source with cargo.</summary>
public static class RustCargo {

    public static string Find() {
        var configured = RustConfig.Current.CargoPath;
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        var candidates = new List<string>();
        var cargoHome = Environment.GetEnvironmentVariable("CARGO_HOME");
        if (!string.IsNullOrEmpty(cargoHome)) candidates.Add(Path.Combine(cargoHome, "bin", "cargo.exe"));
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            if (dir.Trim().Length > 0) candidates.Add(Path.Combine(dir.Trim(), "cargo.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cargo", "bin", "cargo.exe"));
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed)) {
            candidates.Add(Path.Combine(drive.Name, "Rust", "cargo", "bin", "cargo.exe"));
            candidates.Add(Path.Combine(drive.Name, "Rust", ".cargo", "bin", "cargo.exe"));
            candidates.Add(Path.Combine(drive.Name, "cargo", "bin", "cargo.exe"));
        }
        return candidates.FirstOrDefault(c => { try { return File.Exists(c); } catch { return false; } });
    }

    /// <summary>cargo's environment: CARGO_HOME and RUSTUP_HOME next to a cargo that is not on the
    /// default path, and a build id when the source has no .git (the mod host's build script needs one).</summary>
    public static Dictionary<string, string> BuildEnv(string cargo, string root) {
        var env = new Dictionary<string, string>();
        var bin = Path.GetDirectoryName(cargo);
        var home = Path.GetDirectoryName(bin);
        env["CARGO_HOME"] = home;
        var rustup = Path.Combine(Path.GetDirectoryName(home) ?? home, "rustup");
        if (Environment.GetEnvironmentVariable("RUSTUP_HOME") == null && Directory.Exists(rustup)) env["RUSTUP_HOME"] = rustup;
        env["PATH"] = bin + ";" + Environment.GetEnvironmentVariable("PATH");
        if (!Directory.Exists(Path.Combine(root, ".git")) && Environment.GetEnvironmentVariable("HORIZON_GAME_BUILD_ID") == null)
            env["HORIZON_GAME_BUILD_ID"] = "local-pcl";
        env["CARGO_TERM_COLOR"] = "never";
        return env;
    }

    /// <summary>cargo build --profile fast -p horizon-game -p horizon-prepare.</summary>
    public static async Task Build(RustBuild build, RustProgress task) {
        if (RustGame.Current?.Running == true) throw new InvalidOperationException("请退出 Rust 游戏后再更新运行文件。");
        var cargo = Find() ?? throw new FileNotFoundException("找不到 cargo.exe。请安装 Rust，或在「Rust → 设置」里指定 cargo.exe 的位置。");
        if (build.Root == null || !build.IsCheckout) throw new DirectoryNotFoundException("没有找到 Rust 客户端源码（含 Cargo.toml 与 research-lock.json 的文件夹）。");
        task.Status = "正在编译（首次编译可能需要半小时以上）";
        task.Log("cargo: " + cargo);
        task.Log("源码: " + build.Root);
        int compiled = 0;
        string target = Path.Combine(build.Root, "target");
        string[] args = ["build", "--locked", "--target-dir", target, "--profile", "fast", "-p", "horizon-game", "-p", "horizon-prepare"];
        var result = await RustProc.Run(RustProc.Info(cargo, build.Root, args, BuildEnv(cargo, build.Root)), (line, err) => {
            task.Log(line);
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("Compiling ")) {
                compiled++;
                task.Status = "正在编译 " + trimmed.Substring(10).Split(' ')[0] + "（已完成 " + compiled + " 个）";
            }
        }, task.Token, 256 * 1024);
        if (result.ExitCode != 0) {
            var errors = result.Error.Split('\n').Where(l => l.StartsWith("error")).Take(3);
            throw new InvalidOperationException("cargo 退出码 " + result.ExitCode + "\n" + string.Join("\n", errors));
        }
        task.Status = "正在安装独立 Rust 客户端";
        await InstallRuntime(build.Root, Path.Combine(target, "fast"), task.Token);
        task.Status = "编译完成，运行文件已更新";
        RustBuild.Detect();
    }

    public static async Task InstallRuntime(string source, string buildOutput, CancellationToken token) {
        string destination = Path.Combine(source, "runtime");
        string previous = Path.Combine(source, "runtime.previous");
        string staging = Path.Combine(source, ".runtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try {
            foreach (string name in new[] { "horizon-client.exe", "horizon-prepare.exe", "dxcompiler.dll", "dxil.dll" }) {
                string file = Path.Combine(buildOutput, name);
                if (name.EndsWith(".exe") || File.Exists(file))
                    File.Copy(file, Path.Combine(staging, name));
            }
            File.Copy(Path.Combine(source, "research-lock.json"), Path.Combine(staging, "research-lock.json"));
            const string parity = @"mods\horizon\src\test\java\dev\horizonlab\parity";
            var javaSources = Path.Combine(source, parity);
            foreach (string path in Directory.EnumerateFiles(javaSources, "*.java", SearchOption.AllDirectories)) {
                string copy = Path.Combine(staging, parity, path.Substring(javaSources.Length + 1));
                Directory.CreateDirectory(Path.GetDirectoryName(copy));
                File.Copy(path, copy);
            }

            var manifest = RustJson.Parse(File.ReadAllText(Path.Combine(staging, "research-lock.json")));
            string version = RustJson.Str(manifest, "minecraft", "version");
            var client = await RustProc.Run(RustProc.Info(Path.Combine(staging, "horizon-client.exe"), staging,
                ["--launch-api"]), null, token);
            var prepare = await RustProc.Run(RustProc.Info(Path.Combine(staging, "horizon-prepare.exe"), staging,
                ["--launch-api", "--root", staging]), null, token);
            if (string.IsNullOrEmpty(version) || client.ExitCode != 0 || prepare.ExitCode != 0 ||
                RustJson.Str(RustJson.Parse(client.Output), "minecraft") != version ||
                RustJson.Str(RustJson.Parse(prepare.Output), "minecraft") != version)
                throw new InvalidDataException("编译产物与运行目录的版本清单不一致。");
            var api = RustJson.Arr(RustJson.Get(RustJson.Parse(client.Output), "options")) ?? [];
            if (!api.Any(o => RustJson.Str(o, "name") == "--developer-single-player"))
                throw new InvalidDataException("编译的客户端没有本地单人启动接口。");

            token.ThrowIfCancellationRequested();
            if (Directory.Exists(destination)) {
                if (Directory.Exists(previous)) Directory.Delete(previous, true);
                Directory.Move(destination, previous);
            }
            try {
                Directory.Move(staging, destination);
            } catch {
                if (!Directory.Exists(destination) && Directory.Exists(previous)) Directory.Move(previous, destination);
                throw;
            }
            if (Directory.Exists(previous)) {
                try { Directory.Delete(previous, true); }
                catch (IOException e) { RustLog.Write("旧运行目录暂未清理：" + e.Message); }
                catch (UnauthorizedAccessException e) { RustLog.Write("旧运行目录暂未清理：" + e.Message); }
            }
        } finally {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }
}
