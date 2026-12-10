#nullable disable
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PCLCS.Rust;

    /// <summary>A game folder: saves, packs, mods and options of its own (--game-dir).</summary>
    public sealed class RustInstance
    {
        public string Name;
        public string Dir => Path.Combine(RustPaths.Instances, Name);
        public string Saves => Path.Combine(Dir, "saves");
        public string ResourcePacks => Path.Combine(Dir, "resourcepacks");
        public string ShaderPacks => Path.Combine(Dir, "shaderpacks");
        public string Mods => Path.Combine(Dir, "horizon-mods");
        public string Screenshots => Path.Combine(Dir, "screenshots");
        public string Logs => Path.Combine(Dir, "logs");
        public string CrashReports => Path.Combine(Dir, "crash-reports");
        public string Disabled(string kind) => Path.Combine(Dir, ".pcl-disabled", kind);
        private string ConfigFile => Path.Combine(Dir, "pcl3-instance.json");

        // Per-instance window settings; UseGlobal follows 设置 → 启动.
        public bool UseGlobal = true;
        public int WindowMode;
        public int WindowWidth = 1280;
        public int WindowHeight = 720;
        public string Description = "";
        public DateTime LastPlayed;

        public static List<RustInstance> All()
        {
            Directory.CreateDirectory(RustPaths.Instances);
            var list = Directory.GetDirectories(RustPaths.Instances)
                .Select(d => Load(Path.GetFileName(d)))
                .OrderByDescending(i => i.LastPlayed).ThenBy(i => i.Name, StringComparer.CurrentCulture)
                .ToList();
            if (list.Count == 0) list.Add(Create("默认实例"));
            return list;
        }

        /// <summary>The instance chosen on the launch page (the last played one by default).</summary>
        public static RustInstance Selected
        {
            get
            {
                var all = All();
                return all.FirstOrDefault(i => i.Name == RustConfig.Current.LastInstance) ?? all[0];
            }
        }

        public static RustInstance Load(string name)
        {
            var i = new RustInstance { Name = name };
            try
            {
                if (File.Exists(i.ConfigFile))
                {
                    var d = RustJson.Parse(File.ReadAllText(i.ConfigFile));
                    i.UseGlobal = RustJson.Get(d, "UseGlobal") as bool? ?? true;
                    i.WindowMode = (int)RustJson.Long(d, "WindowMode");
                    i.WindowWidth = Math.Max(640, (int)RustJson.Long(d, "WindowWidth"));
                    i.WindowHeight = Math.Max(360, (int)RustJson.Long(d, "WindowHeight"));
                    i.Description = RustJson.Str(d, "Description") ?? "";
                    var played = RustJson.Str(d, "LastPlayed");
                    if (played != null && DateTime.TryParse(played, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t)) i.LastPlayed = t;
                }
            }
            catch (Exception e) { RustLog.Write("instance " + name + ": " + e.Message); }
            return i;
        }

        public void Save()
        {
            Directory.CreateDirectory(Dir);
            var d = new Dictionary<string, object>
            {
                ["UseGlobal"] = UseGlobal,
                ["WindowMode"] = WindowMode,
                ["WindowWidth"] = WindowWidth,
                ["WindowHeight"] = WindowHeight,
                ["Description"] = Description,
                ["LastPlayed"] = LastPlayed == default ? "" : LastPlayed.ToString("o"),
            };
            File.WriteAllText(ConfigFile, RustJson.Write(d));
        }

        public static RustInstance Create(string name)
        {
            var i = new RustInstance { Name = name };
            Directory.CreateDirectory(i.Dir);
            foreach (var d in new[] { i.Saves, i.ResourcePacks, i.ShaderPacks, i.Mods }) Directory.CreateDirectory(d);
            i.Save();
            return i;
        }

        public void Rename(string newName)
        {
            var target = Path.Combine(RustPaths.Instances, newName);
            if (Directory.Exists(target)) throw new IOException("已有同名实例。");
            Directory.Move(Dir, target);
            if (RustConfig.Current.LastInstance == Name) { RustConfig.Current.LastInstance = newName; RustConfig.Current.Save(); }
            Name = newName;
        }

        /// <summary>Moves the folder to the Recycle Bin rather than deleting it.</summary>
        public void Delete()
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(Dir,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }

        public sealed class World
        {
            public string Folder;
            public string Path;
            public DateTime LastPlayed;
        }

        public List<World> Worlds()
        {
            if (!Directory.Exists(Saves)) return new List<World>();
            return Directory.GetDirectories(Saves)
                .Where(d => File.Exists(System.IO.Path.Combine(d, "level.dat")))
                .Select(d => new World
                {
                    Folder = System.IO.Path.GetFileName(d),
                    Path = d,
                    LastPlayed = File.GetLastWriteTime(System.IO.Path.Combine(d, "level.dat")),
                })
                .OrderByDescending(w => w.LastPlayed).ToList();
        }

        public sealed class ContentFile
        {
            public string Name;
            public string Path;
            public bool Enabled;
            public bool IsFolder;
            public long Size;
            public DateTime Modified;
        }

        /// <summary>Packs or mods of one kind ("resourcepacks", "shaderpacks", "horizon-mods"),
        /// enabled ones in the game's folder, disabled ones parked under .pcl-disabled.</summary>
        public List<ContentFile> Content(string kind)
        {
            var list = new List<ContentFile>();
            void Scan(string dir, bool enabled)
            {
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir))
                {
                    var name = System.IO.Path.GetFileName(f);
                    if (name.StartsWith(".") || name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".part")) continue;
                    var info = new FileInfo(f);
                    list.Add(new ContentFile { Name = name, Path = f, Enabled = enabled, Size = info.Length, Modified = info.LastWriteTime });
                }
                foreach (var d in Directory.GetDirectories(dir))
                {
                    var name = System.IO.Path.GetFileName(d);
                    if (name.StartsWith(".")) continue;
                    list.Add(new ContentFile { Name = name, Path = d, Enabled = enabled, IsFolder = true, Modified = Directory.GetLastWriteTime(d) });
                }
            }
            Scan(System.IO.Path.Combine(Dir, kind), true);
            Scan(Disabled(kind), false);
            return list.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public void SetEnabled(string kind, ContentFile file, bool enabled)
        {
            var targetDir = enabled ? System.IO.Path.Combine(Dir, kind) : Disabled(kind);
            Directory.CreateDirectory(targetDir);
            var target = System.IO.Path.Combine(targetDir, file.Name);
            if (file.IsFolder) Directory.Move(file.Path, target); else File.Move(file.Path, target);
        }

        public void Remove(ContentFile file)
        {
            if (file.IsFolder)
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(file.Path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(file.Path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }

        /// <summary>Copies dropped files into the folder the kind belongs to.</summary>
        public int Import(string kind, IEnumerable<string> paths)
        {
            var dir = System.IO.Path.Combine(Dir, kind);
            Directory.CreateDirectory(dir);
            if (kind == "saves")
            {
                var worlds = paths.Select(p => System.IO.Path.GetFullPath(p).TrimEnd('\\', '/')).ToArray();
                foreach (var world in worlds)
                    if (!File.Exists(System.IO.Path.Combine(world, "level.dat")))
                        throw new InvalidDataException("存档缺少 level.dat：" + world);
                foreach (var world in worlds) ImportWorld(world, dir);
                return worlds.Length;
            }
            int n = 0;
            foreach (var p in paths)
            {
                var target = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(p));
                if (File.Exists(p)) { File.Copy(p, target, true); n++; }
                else if (Directory.Exists(p)) { CopyDir(p, target); n++; }
            }
            return n;
        }

        private static void ImportWorld(string source, string saves)
        {
            if (saves.StartsWith(source + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(source, saves, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("不能把包含目标存档目录的文件夹导入自身。");
            var name = System.IO.Path.GetFileName(source);
            var staging = System.IO.Path.Combine(saves, ".import-" + Guid.NewGuid().ToString("N"));
            try
            {
                CopyDir(source, staging);
                for (int copy = 1; ; copy++)
                {
                    var target = System.IO.Path.Combine(saves, copy == 1 ? name : $"{name} ({copy})");
                    if (Directory.Exists(target) || File.Exists(target)) continue;
                    try { Directory.Move(staging, target); return; }
                    catch (IOException) when (Directory.Exists(target) || File.Exists(target)) { }
                }
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
            }
        }

        private static void CopyDir(string from, string to)
        {
            if ((File.GetAttributes(from) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("不能复制目录链接：" + from);
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from)) File.Copy(f, System.IO.Path.Combine(to, System.IO.Path.GetFileName(f)), true);
            foreach (var d in Directory.GetDirectories(from)) CopyDir(d, System.IO.Path.Combine(to, System.IO.Path.GetFileName(d)));
        }
    }
