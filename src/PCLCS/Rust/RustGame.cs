#nullable disable
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PCLCS.Rust;

    /// <summary>Starts horizon-client for offline single player and watches it until it ends.</summary>
    public sealed class RustGame
    {
        public static RustGame Current { get; private set; }
        public static event Action<RustGame> Started;
        public static event Action<RustGame> Exited;
        /// <summary>Arguments appended as-is after the Launch API ones (used by tests, e.g. --offscreen).</summary>
        public static List<string> ExtraArguments { get; } = new List<string>();

        public RustInstance RustInstance;
        public string World;
        public Process Process;
        public DateTime StartTime;
        public int ExitCode;
        public string CrashReport;
        public bool WindowShown;
        /// <summary>The actual game process, logging directly to <see cref="OutputLog"/>.</summary>
        public bool Running => Process != null && !Process.HasExited;
        public string OutputLog => Path.Combine(RustInstance.Logs, "launcher-output.log");

        /// <summary>The last lines the game printed.</summary>
        public string[] Lines()
        {
            try
            {
                using var stream = new FileStream(OutputLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length > 256 * 1024) stream.Seek(-256 * 1024, SeekOrigin.End);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd().Replace("\r", "").Split('\n').Where(l => l.Length > 0).ToArray();
            }
            catch { return new string[0]; }
        }

        /// <summary>Builds the command line from the Launch API (docs/api/launch.md) and starts the game.
        /// <paramref name="step"/> reports each stage for the launch panel.</summary>
        public static async Task<RustGame> Launch(RustBuild build, RustInstance instance, string world, Action<string> step, CancellationToken token)
        {
            if (Current != null && Current.Running) throw new InvalidOperationException("游戏已在运行中。");
            step("检查 Rust 客户端");
            if (!build.HasBinaries) throw new FileNotFoundException("没有找到 Rust 客户端程序（horizon-client.exe），请先编译。");
            if (!await build.ReadLaunchApi()) throw new InvalidOperationException("无法读取 horizon-client 的启动接口（--launch-api）。");
            token.ThrowIfCancellationRequested();

            step("检查游戏资源");
            var check = await build.CheckResources();
            if (!check.ok) throw new ResourcesMissingException(check.detail);
            token.ThrowIfCancellationRequested();

            step("整理启动参数");
            var args = new List<string>();
            void Add(string option, string value = null)
            {
                if (!build.Options.Contains(option)) throw new InvalidOperationException("这个构建不支持启动参数 " + option + "。");
                args.Add(option);
                if (value != null) args.Add(value);
            }
            Add("--developer-single-player");
            Add("--resources", build.Resources);
            Add("--game-dir", instance.Dir);
            Add("--home", instance.Dir);
            var s = RustConfig.Current;
            int mode = instance.UseGlobal ? s.WindowMode : instance.WindowMode;
            int width = instance.UseGlobal ? s.WindowWidth : instance.WindowWidth;
            int height = instance.UseGlobal ? s.WindowHeight : instance.WindowHeight;
            if (mode == 2) Add("--fullscreen");
            else if (mode == 1) { Add("--width", width.ToString()); Add("--height", height.ToString()); }
            if (!string.IsNullOrWhiteSpace(s.PlayerName)) { args.Add("--name"); args.Add(s.PlayerName.Trim()); }
            if (!string.IsNullOrEmpty(world))
            {
                if (world != Path.GetFileName(world) || !File.Exists(Path.Combine(instance.Saves, world, "level.dat")))
                    throw new DirectoryNotFoundException("存档「" + world + "」已不存在。");
                Add("--quickPlaySingleplayer", world);
            }
            Directory.CreateDirectory(instance.Dir);

            step("启动游戏进程");
            var env = new Dictionary<string, string>
            {
                ["HORIZON_TELEMETRY_URL"] = "off",
                ["HORIZON_SESSION_FILE"] = null,
                ["HORIZON_ACCOUNT_SESSIONS"] = null,
            };
            args.AddRange(ExtraArguments);
            var run = new RustGame { RustInstance = instance, World = world, StartTime = DateTime.Now };
            Directory.CreateDirectory(instance.Logs);
            var info = RustProc.Info(build.Client, instance.Dir, args, env);
            RustLog.Write("> " + RustProc.Quote(info.FileName) + " " + info.Arguments);
            token.ThrowIfCancellationRequested();
            run.Process = RustGameProcess.Start(info, run.OutputLog);
            Current = run;
            run.Process.Exited += (o, e) => run.OnExit();
            run.Process.EnableRaisingEvents = true;
            try {
                run.Process.PriorityClass = s.Priority == 0 ? ProcessPriorityClass.AboveNormal :
                    s.Priority == 2 ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
            } catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }

            step("等待游戏窗口");
            for (int i = 0; i < 600 && !run.Process.HasExited; i++)
            {
                if (token.IsCancellationRequested) { run.Kill(); token.ThrowIfCancellationRequested(); }
                run.Process.Refresh();
                try {
                    if (run.Process.MainWindowHandle != IntPtr.Zero) { run.WindowShown = true; break; }
                } catch (InvalidOperationException) when (run.Process.HasExited) { break; }
                await Task.Delay(200);
            }
            if (run.Process.HasExited && !run.WindowShown)
            {
                run.Process.WaitForExit();
                run.ReadExit();
                throw new GameExitedException(run);
            }
            instance.LastPlayed = DateTime.Now;
            instance.Save();
            s.LastInstance = instance.Name;
            s.Save();
            Started?.Invoke(run);
            return run;
        }

        private void ReadExit()
        {
            try { ExitCode = Process.ExitCode; } catch { }
            const string crash = "Horizon: crash report saved to ";
            var line = Lines().LastOrDefault(l => l.StartsWith(crash));
            if (line != null) CrashReport = line.Substring(crash.Length).Trim();
        }

        private void OnExit()
        {
            try { Process.WaitForExit(); } catch { }
            ReadExit();
            RustLog.Write("game exited with " + ExitCode);
            Exited?.Invoke(this);
        }

        public void Kill() { if (Process != null) RustProc.KillTree(Process); }

        /// <summary>A short explanation of a non-zero exit code (docs/api/launch.md).</summary>
        public string ExitReason()
        {
            var tail = Lines().Reverse().Where(l => l.StartsWith("Horizon:") || l.Contains("error") || l.Contains("Error")).Take(4).Reverse();
            var detail = string.Join("\n", tail);
            switch (ExitCode)
            {
                case 0: return "游戏已正常退出。";
                case 2: return "游戏拒绝了启动参数（退出码 2）。\n" + detail;
                case 101: return "游戏崩溃了（退出码 101）。" + (CrashReport != null ? "\n崩溃报告：" + CrashReport : "") + "\n" + detail;
                case 1: return "游戏因错误退出（退出码 1）。" + (CrashReport != null ? "\n崩溃报告：" + CrashReport : "") + "\n" + detail;
                default: return "游戏异常退出（退出码 " + ExitCode + "）。\n" + detail;
            }
        }

        public string LatestLog => File.Exists(Path.Combine(RustInstance.Logs, "latest.log")) ? Path.Combine(RustInstance.Logs, "latest.log") : OutputLog;
    }

    public sealed class ResourcesMissingException : Exception
    {
        public ResourcesMissingException(string detail) : base("游戏资源尚未准备好。\n" + detail) { }
    }

    public sealed class GameExitedException : Exception
    {
        public RustGame Run;
        public GameExitedException(RustGame run) : base(run.ExitReason()) { Run = run; }
    }
