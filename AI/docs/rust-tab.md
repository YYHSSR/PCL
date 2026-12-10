# Rust 版入口（顶部「Rust」选项卡）

PCL-YYH 在标题栏「下载」与「设置」之间多了一个 **Rust** 选项卡，用来编译、下载、管理和启动 Rust 版 Minecraft 26.3（Horizon 客户端）。原有的 Java 版启动、下载与设置流程没有改动。

## 目录

| 位置 | 内容 |
| --- | --- |
| `rust/` | Horizon 源码、依赖锁和资源导出器。Cargo 中间产物位于 `rust/target/`，编译成功后会更新 `rust/runtime/` 中的客户端、资源准备器、版本清单和导出器源码。 |
| `src/PCLCS/Rust/` | C# 后端（`PCLCS.Rust` 命名空间）：路径与设置、下载器、cargo 编译、Minecraft 26.3 下载与资源准备、实例与内容管理、游戏启动。 |
| `src/Plain Craft Launcher 2/Modules/ModRust.vb` | 把后端任务包装成 PCL 的 `LoaderCombo`（显示在任务管理中，可取消），处理启动后的窗口行为与游戏异常退出提示。 |
| `src/Plain Craft Launcher 2/Pages/PageRust/` | 左侧导航与四个子页面：启动、实例、下载与编译、设置。使用 PCL 自己的控件，所以切换动画与其他页面一致。 |
| `.minecraft-rust/`（EXE 旁，运行时生成） | Rust 版的游戏文件、实例、资源和 `rust-settings.json`，与 Java 版 `.minecraft-java/` 独立。可用环境变量 `PCL_RUST_DATA` 改到别处。 |
| `.minecraft-java/.launcher/` | 启动器设置、日志和辅助文件，首次运行时会迁移原来的顶层 `PCL/` 文件夹。 |

## 使用顺序

1. 若没有现成的运行文件，在 Rust → 下载与编译中点 **编译客户端**。编译成功后可清理 `rust/target/`，启动器会优先使用 `rust/runtime/`。
2. 同页 **下载并准备**：下载 26.3 版本信息、客户端、服务端和 Java 25，然后生成客户端资源。
3. Rust → 启动：填玩家名、选实例和存档，点 **启动游戏**。

## 路由

`FormMain.PageType.Rust = 10`（不复用已删除页面用过的 2、4、9）；子页面 `RustLaunch/RustInstance/RustDownload/RustSetup = 0..3`。冒烟测试 `Rust tab pages load and instance content toggles between enabled and disabled` 覆盖页面加载和内容启用/禁用。

## 编译源码时的注意

- 源码文件夹自动查找：设置中指定的路径 → EXE 所在目录向上查找 `research-lock.json` 或 `rust/research-lock.json`。
- 源码没有 `.git`，编译时启动器会设置 `HORIZON_GAME_BUILD_ID=local-pcl`。
- 从 Rust-Mc 更新源码时，只需同步 `rust/Cargo.toml` 成员列表里的 crate，以及 `tools/layering/mod_vocab_state.json`、`tools/mixins/`、`packaging/` 中被构建脚本读取的文件。
