#nullable disable
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PCLCS.Rust;

    /// <summary>Downloads the pinned Minecraft version from Mojang's own servers in the official
    /// launcher's layout, then prepares the Rust client's resources from it with horizon-prepare.</summary>
    public static class RustMinecraft
    {
        private const string Manifest = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
        private const string Objects = "https://resources.download.minecraft.net/";
        private const string JavaIndex = "https://launchermeta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json";
        public const string PrepareTitle = "Rust 版 Minecraft 下载与准备";

        public static string VersionDir(string version) => Path.Combine(RustPaths.Minecraft, "versions", version);
        public static string VersionJson(string version) => Path.Combine(VersionDir(version), version + ".json");

        /// <summary>What is already on disk, for the download page.</summary>
        public sealed class Status
        {
            public bool VersionJson, ClientJar, ServerJar, Java, Resources;
            public string JavaHome;
            public string ResourceDetail = "";
            public bool AllFiles => VersionJson && ClientJar && ServerJar && Java;
        }

        public static async Task<Status> Inspect(RustBuild build)
        {
            var status = new Status();
            var v = build.Version;
            status.VersionJson = File.Exists(VersionJson(v));
            status.ClientJar = File.Exists(Path.Combine(VersionDir(v), v + ".jar"));
            status.ServerJar = File.Exists(RustPaths.ServerJar(v));
            status.JavaHome = FindJava(build.JavaMajor, v);
            status.Java = status.JavaHome != null;
            var check = await build.CheckResources();
            status.Resources = check.ok;
            status.ResourceDetail = check.detail;
            return status;
        }

        /// <summary>A JDK of the pinned major version with javac: Mojang's runtime downloaded here
        /// first, then the usual install folders and JAVA_HOME.</summary>
        public static string FindJava(int major, string version)
        {
            var homes = new List<string>();
            try
            {
                var json = File.Exists(VersionJson(version)) ? RustJson.Parse(File.ReadAllText(VersionJson(version))) : null;
                var component = RustJson.Str(json, "javaVersion", "component");
                if (component != null) homes.Add(RuntimeHome(component));
            }
            catch { }
            var runtimeRoot = Path.Combine(RustPaths.Minecraft, "runtime");
            if (Directory.Exists(runtimeRoot))
                foreach (var dir in Directory.GetDirectories(runtimeRoot))
                    homes.Add(Path.Combine(dir, "windows-x64", Path.GetFileName(dir)));
            var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
            if (!string.IsNullOrEmpty(javaHome)) homes.Add(javaHome);
            foreach (var parent in new[] { @"Java", @"Eclipse Adoptium", @"Microsoft", @"Zulu", @"BellSoft", @"Amazon Corretto", @"Semeru" })
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), parent);
                if (Directory.Exists(folder)) homes.AddRange(Directory.GetDirectories(folder));
            }
            foreach (var home in homes.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!File.Exists(Path.Combine(home, "bin", "javac.exe")) || !File.Exists(Path.Combine(home, "bin", "java.exe"))) continue;
                if (ReleaseMajor(home) == major) return home;
            }
            return null;
        }

        private static string RuntimeHome(string component) => Path.Combine(RustPaths.Minecraft, "runtime", component, "windows-x64", component);

        private static int ReleaseMajor(string home)
        {
            try
            {
                var release = Path.Combine(home, "release");
                if (!File.Exists(release)) return 0;
                foreach (var line in File.ReadAllLines(release))
                    if (line.StartsWith("JAVA_VERSION="))
                    {
                        var v = line.Substring(13).Trim('"');
                        var first = v.Split('.')[0];
                        if (first == "1" && v.Split('.').Length > 1) first = v.Split('.')[1];
                        return int.TryParse(first, out int m) ? m : 0;
                    }
            }
            catch { }
            return 0;
        }

        /// <summary>The whole way: game files, server jar, Java, then horizon-prepare.</summary>
        public static async Task Run(RustBuild build, RustProgress task, string fromMinecraftDir = null)
        {
            if (!build.HasBinaries) throw new FileNotFoundException("没有找到 horizon-prepare.exe，请先在「Rust → 下载与编译」中编译 Rust 客户端。");
            var token = task.Token;
            var v = build.Version;
            int threads = RustConfig.Current.Threads;

            // 1. The version file, checked against research-lock.json.
            task.Status = "正在获取 Minecraft " + v + " 的版本信息";
            var json = await VersionFile(build, task);
            var version = RustJson.Parse(json);

            // 2. Client, libraries, assets (unless an existing install is used), and the server jar.
            var jobs = new List<RustFileJob>();
            var client = RustJson.Get(version, "downloads", "client");
            var server = RustJson.Get(version, "downloads", "server");
            if (fromMinecraftDir == null)
            {
                jobs.Add(new RustFileJob { Url = RustJson.Str(client, "url"), Sha1 = RustJson.Str(client, "sha1"), Size = RustJson.Long(client, "size"), Path = Path.Combine(VersionDir(v), v + ".jar") });
                jobs.AddRange(Libraries(version));
            }
            jobs.Add(new RustFileJob { Url = RustJson.Str(server, "url"), Sha1 = RustJson.Str(server, "sha1"), Size = RustJson.Long(server, "size"), Path = RustPaths.ServerJar(v) });
            if (!string.IsNullOrEmpty(build.ClientSha1) && fromMinecraftDir == null && RustJson.Str(client, "sha1") != build.ClientSha1)
                throw new InvalidDataException("Mojang 返回的客户端校验值与 research-lock.json 不一致。");
            if (!string.IsNullOrEmpty(build.ServerSha1) && RustJson.Str(server, "sha1") != build.ServerSha1)
                throw new InvalidDataException("Mojang 返回的服务端校验值与 research-lock.json 不一致。");
            await RustDownloader.Run(jobs, threads, task, "游戏文件");

            if (fromMinecraftDir == null)
            {
                task.Progress = -1;
                task.Status = "正在获取资源索引";
                var index = RustJson.Get(version, "assetIndex");
                var indexPath = Path.Combine(RustPaths.Minecraft, "assets", "indexes", RustJson.Str(index, "id") + ".json");
                await RustDownloader.Run(new[] { new RustFileJob { Url = RustJson.Str(index, "url"), Sha1 = RustJson.Str(index, "sha1"), Size = RustJson.Long(index, "size"), Path = indexPath } }, 1, task, "资源索引");
                var objects = RustJson.Obj(RustJson.Get(RustJson.Parse(File.ReadAllText(indexPath)), "objects")) ?? new Dictionary<string, object>();
                var assets = objects.Values
                    .Select(o => new { Hash = RustJson.Str(o, "hash"), Size = RustJson.Long(o, "size") })
                    .Where(o => o.Hash != null && o.Hash.Length == 40)
                    .GroupBy(o => o.Hash)
                    .Select(g => new RustFileJob
                    {
                        Url = Objects + g.Key.Substring(0, 2) + "/" + g.Key,
                        Sha1 = g.Key,
                        Size = g.First().Size,
                        Path = Path.Combine(RustPaths.Minecraft, "assets", "objects", g.Key.Substring(0, 2), g.Key),
                    }).ToList();
                await RustDownloader.Run(assets, threads, task, "音效与语言资源");
            }

            // 3. Java of the pinned version, with javac (development builds compile their exporters).
            var javaHome = FindJava(build.JavaMajor, v);
            if (javaHome == null)
            {
                var component = RustJson.Str(version, "javaVersion", "component") ?? "java-runtime-epsilon";
                task.Progress = -1;
                task.Status = "正在获取 Java " + build.JavaMajor;
                javaHome = await JavaRuntime(component, task, threads);
                if (!File.Exists(Path.Combine(javaHome, "bin", "javac.exe")))
                    throw new FileNotFoundException("Mojang 的 Java 运行时没有 javac。请安装 JDK " + build.JavaMajor + "（例如 Eclipse Temurin），再重试。");
            }
            task.Log("Java: " + javaHome);

            // 4. horizon-prepare.
            await Prepare(build, task, fromMinecraftDir ?? RustPaths.Minecraft, javaHome);
        }

        private static async Task<string> VersionFile(RustBuild build, RustProgress task)
        {
            var v = build.Version;
            var path = VersionJson(v);
            if (File.Exists(path))
            {
                var existing = File.ReadAllText(path);
                if (build.AcceptedManifestSha1.Count == 0 || build.AcceptedManifestSha1.Contains(RustDownloader.Sha1(File.ReadAllBytes(path)))) return existing;
            }
            string url = null;
            if (build.ManifestSha1.Length > 0) url = "https://piston-meta.mojang.com/v1/packages/" + build.ManifestSha1 + "/" + v + ".json";
            byte[] bytes = null;
            if (url != null)
            {
                try { bytes = await RustDownloader.GetBytes(url, task.Token); }
                catch (Exception e) { task.Log("直接获取版本文件失败，改用版本列表：" + e.Message); }
            }
            if (bytes == null)
            {
                var manifest = RustJson.Parse(await RustDownloader.GetString(Manifest, task.Token));
                var entry = (RustJson.Arr(RustJson.Get(manifest, "versions")) ?? new object[0]).FirstOrDefault(o => RustJson.Str(o, "id") == v)
                    ?? throw new InvalidDataException("Mojang 的版本列表里没有 " + v + "。");
                bytes = await RustDownloader.GetBytes(RustJson.Str(entry, "url"), task.Token);
            }
            var sha = RustDownloader.Sha1(bytes);
            if (build.AcceptedManifestSha1.Count > 0 && !build.AcceptedManifestSha1.Contains(sha))
                throw new InvalidDataException("版本文件校验值 " + sha + " 不在 research-lock.json 认可的列表中。");
            Directory.CreateDirectory(VersionDir(v));
            File.WriteAllBytes(path, bytes);
            task.Log("版本文件：" + path);
            return Encoding.UTF8.GetString(bytes);
        }

        private static IEnumerable<RustFileJob> Libraries(object version)
        {
            foreach (var lib in RustJson.Arr(RustJson.Get(version, "libraries")) ?? new object[0])
            {
                if (!Allowed(lib)) continue;
                var artifact = RustJson.Get(lib, "downloads", "artifact");
                if (artifact != null && RustJson.Str(artifact, "url") is string url && url.Length > 0)
                    yield return new RustFileJob { Url = url, Sha1 = RustJson.Str(artifact, "sha1"), Size = RustJson.Long(artifact, "size"), Path = Path.Combine(RustPaths.Minecraft, "libraries", RustJson.Str(artifact, "path").Replace('/', '\\')) };
                var natives = RustJson.Str(lib, "natives", "windows");
                if (natives != null)
                {
                    var classifier = RustJson.Get(lib, "downloads", "classifiers", natives.Replace("${arch}", "64"));
                    if (classifier != null)
                        yield return new RustFileJob { Url = RustJson.Str(classifier, "url"), Sha1 = RustJson.Str(classifier, "sha1"), Size = RustJson.Long(classifier, "size"), Path = Path.Combine(RustPaths.Minecraft, "libraries", RustJson.Str(classifier, "path").Replace('/', '\\')) };
                }
            }
        }

        /// <summary>The version file's rules for this system (Windows x64).</summary>
        private static bool Allowed(object lib)
        {
            var rules = RustJson.Arr(RustJson.Get(lib, "rules"));
            if (rules == null) return true;
            bool allowed = false;
            foreach (var rule in rules)
            {
                if (RustJson.Get(rule, "features") != null) continue;
                var os = RustJson.Str(rule, "os", "name");
                var arch = RustJson.Str(rule, "os", "arch");
                bool matches = (os == null || os == "windows") && (arch == null || arch == "x86_64" || arch == "x64");
                if (matches) allowed = RustJson.Str(rule, "action") == "allow";
            }
            return allowed;
        }

        private static async Task<string> JavaRuntime(string component, RustProgress task, int threads)
        {
            var index = RustJson.Parse(await RustDownloader.GetString(JavaIndex, task.Token));
            var entry = (RustJson.Arr(RustJson.Get(index, "windows-x64", component)) ?? new object[0]).FirstOrDefault()
                ?? throw new InvalidDataException("Mojang 没有提供 Windows 版的 " + component + "。");
            var manifestUrl = RustJson.Str(entry, "manifest", "url");
            var manifestSha = RustJson.Str(entry, "manifest", "sha1");
            var bytes = await RustDownloader.GetBytes(manifestUrl, task.Token);
            if (manifestSha != null && RustDownloader.Sha1(bytes) != manifestSha) throw new InvalidDataException("Java 清单校验失败。");
            var files = RustJson.Obj(RustJson.Get(RustJson.Parse(Encoding.UTF8.GetString(bytes)), "files")) ?? new Dictionary<string, object>();
            var home = RuntimeHome(component);
            var jobs = new List<RustFileJob>();
            foreach (var kv in files)
            {
                if (kv.Key.Contains("..")) throw new InvalidDataException("Java 清单含有不安全的路径。");
                var target = Path.Combine(home, kv.Key.Replace('/', '\\'));
                var type = RustJson.Str(kv.Value, "type");
                if (type == "directory") { Directory.CreateDirectory(target); continue; }
                if (type != "file") continue;
                var raw = RustJson.Get(kv.Value, "downloads", "raw");
                jobs.Add(new RustFileJob { Url = RustJson.Str(raw, "url"), Sha1 = RustJson.Str(raw, "sha1"), Size = RustJson.Long(raw, "size"), Path = target });
            }
            await RustDownloader.Run(jobs, threads, task, "Java 运行时（" + (RustJson.Str(entry, "version", "name") ?? component) + "）");
            return home;
        }

        /// <summary>Runs horizon-prepare --prepare --complete with JSON progress.</summary>
        public static async Task Prepare(RustBuild build, RustProgress task, string minecraftDir, string javaHome)
        {
            string root = build.PrepareRoot;
            task.Status = "正在准备 Rust 客户端资源（首次约需数分钟）";
            task.Progress = 0;
            var args = new List<string>
            {
                "--prepare", "--root", root, "--output", build.Resources,
                "--minecraft-dir", minecraftDir, "--server-jar", RustPaths.ServerJar(build.Version),
                "--complete", "--progress", "json",
            };
            if (javaHome != null) args.AddRange(new[] { "--java-home", javaHome });
            var env = new Dictionary<string, string>();
            if (javaHome != null)
            {
                env["JAVA_HOME"] = javaHome;
                env["PATH"] = Path.Combine(javaHome, "bin") + ";" + Environment.GetEnvironmentVariable("PATH");
            }
            Directory.CreateDirectory(build.Resources);
            string lastError = null;
            var result = await RustProc.Run(RustProc.Info(build.Preparer, root, args, env), (line, err) =>
            {
                var item = line.StartsWith("{") ? Safe(() => RustJson.Parse(line)) : null;
                if (item == null) { task.Log(line); return; }
                var message = RustJson.Str(item, "message");
                var error = RustJson.Str(item, "error");
                var fraction = RustJson.Get(item, "fraction");
                if (fraction != null) task.Progress = Convert.ToDouble(fraction);
                if (message != null) { task.Log(message); task.Status = "准备资源：" + message; }
                if (error != null) { task.Log("错误：" + error); lastError = error; }
            }, task.Token, 256 * 1024);
            if (result.ExitCode != 0)
                throw new InvalidOperationException("资源准备失败（退出码 " + result.ExitCode + "）\n" + (lastError ?? RustText.FirstLine(result.Error)));
            task.Status = "资源已就绪";
        }

        private static object Safe(Func<object> f) { try { return f(); } catch { return null; } }
    }
