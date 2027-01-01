# SuperDownload 命令行（CLI）使用指南

[English](cli-usage.md) | **简体中文**

`SuperDownload.ConsoleApp` 同时支持无参数启动进入交互式 htop 风格 TUI，以及基于 `System.CommandLine` 的完整命令行（CLI）模式，适用于脚本自动化、CI/CD 集成与快速单次下载。

---

## 1. 入口模式

| 调用方式 | 行为说明 |
| :--- | :--- |
| `SuperDownload.ConsoleApp` | 启动交互式下载中心（TUI）。 |
| `SuperDownload.ConsoleApp <url> [选项]` | `download <url> [选项]` 的根命令快捷方式。 |
| `SuperDownload.ConsoleApp curl ...` | 直接透传 `curl` 命令（由 `InputUrlParser` 解析）。 |
| `SuperDownload.ConsoleApp <子命令> ...` | 执行对应子命令（`download`、`resume`、`config`、`history`、`update`、`about`、`completion`）。 |
| `SuperDownload.ConsoleApp --help` / `--version` | 显示本地化帮助信息或当前版本号。 |

---

## 2. `download`（与根命令快捷下载）

在非交互模式下从 HTTP/HTTPS 链接、脏链接/Markdown 链接、镜像列表或 `curl` 命令下载文件。

```bash
SuperDownload.ConsoleApp download <input> [选项]
SuperDownload.ConsoleApp <input> [选项]
```

### 常用选项（仅本次运行生效，不修改配置文件）

| 选项 | 短参数 | 说明 |
| :--- | :--- | :--- |
| `--dir <path>` | `-d` | 覆盖本次下载的保存目录。 |
| `--output <name>` | `-o` | 覆盖本次下载的输出文件名（仅限文件名，目录请用 `--dir`）。 |
| `--overwrite` | — | 目标文件已存在时直接覆盖，不自动重命名。 |
| `--conflict <mode>` | — | 文件冲突策略：`ask`、`keep` 或 `overwrite`。 |
| `--limit-rate <rate>` | — | 限制下载速度（如 `500K`、`10M`、`100Mbps`，`0` 表示不限速）。 |
| `--mirror <url>` | `-m` | 添加镜像下载链接（可多次传入）。 |
| `--hash <digest>` | — | 期望的文件校验哈希（如 `sha256:<hex>` 或十六进制摘要）。 |
| `--header <header>` | `-H` | 添加自定义 HTTP 请求头，格式为 `'Name: Value'`（可多次传入）。 |
| `--proxy <proxy>` | `-x` | 代理设置：`http://...`、`socks5://...`、`system` 或 `direct`。 |
| `--user-agent <ua>` | `-A` | 覆盖 HTTP `User-Agent` 请求头。 |
| `--referer <url>` | `-e` | 覆盖 HTTP `Referer` 请求头。 |
| `--cookie <cookie>` | `-b` | 覆盖 HTTP `Cookie` 请求头。 |
| `--insecure` | `-k` | 本次运行允许不安全的 TLS/SSL 证书。 |
| `--quiet` | `-q` | 静默模式，抑制非必要提示输出。 |

> [!NOTE]
> `--overwrite` 与 `--conflict` 不能存在语义冲突。若同时传入 `--overwrite` 与 `--conflict keep`（或 `--conflict ask`），程序将直接报参数错误并返回退出码 `2`（`InvalidInput`）。

### 叠加 `curl` 透传参数

由于 `curl` 自带 `-H`、`-A`、`-X` 等参数，若需同时使用 SuperDownload 的 CLI 选项与 `curl` 命令，请使用 `--` 分隔：

```bash
SuperDownload.ConsoleApp download -d ./downloads --limit-rate 20M -A "MyAgent/1.0" -- \
  curl -H "Authorization: Bearer token" -e "https://ref.example.com/" "https://example.com/archive.tar.gz"
```

**参数覆盖优先级（从高到低）：**
1. **显式 CLI 选项**（如 `-A "MyAgent/1.0"`、`-H`、`-d`、`--limit-rate`）
2. **`curl` 解析结果**（请求头、`Referer`、`Cookie`、`User-Agent`、`Authorization`）
3. **配置文件默认值**（`settings.superdownload.jsonc`）

---

## 3. 子命令说明

### `resume` — 查看或恢复未完成断点任务

```bash
SuperDownload.ConsoleApp resume                  # 列出未完成任务（等同于 `resume list`）
SuperDownload.ConsoleApp resume list             # 列出未完成任务（含 1-based 序号与完整性状态）
SuperDownload.ConsoleApp resume <序号|文件名>     # 按序号或文件名关键字恢复单个任务
SuperDownload.ConsoleApp resume --all            # 恢复所有有效的未完成任务
```

### `config` — 查看、校验或编辑配置

```bash
SuperDownload.ConsoleApp config                  # 输出 settings.superdownload.jsonc 路径
SuperDownload.ConsoleApp config path             # 输出 settings.superdownload.jsonc 路径
SuperDownload.ConsoleApp config show             # 显示当前生效的配置摘要
SuperDownload.ConsoleApp config validate         # 校验 JSONC 语法与反序列化是否有效
SuperDownload.ConsoleApp config edit             # 使用编辑器打开 settings.superdownload.jsonc
```

> [!TIP]
> 在 Linux / macOS 及无图形界面（SSH/Headless）环境下，`config edit` 会依次检查 `$VISUAL`、`$EDITOR`、桌面默认打开器（存在图形会话时尝试 `open`/`xdg-open`），并自动兜底探测 `nano` / `vi`；若均不可用，将输出友好的环境变量配置提示并安全退出。

### `history` — 查看或清空下载历史

```bash
SuperDownload.ConsoleApp history                 # 列出最近 20 条下载历史
SuperDownload.ConsoleApp history list -n 50      # 列出最近 50 条下载历史（`--limit`）
SuperDownload.ConsoleApp history clear           # 清空所有已保存的下载历史
```

### `update` — 检查应用更新

```bash
SuperDownload.ConsoleApp update                         # 按当前配置通道检查更新
SuperDownload.ConsoleApp update --channel prerelease    # 指定检查 `stable` 或 `prerelease` 通道（`-c`）
```

### `about` — 版本与环境诊断

```bash
SuperDownload.ConsoleApp about
```

输出应用版本、SwarmShift™ 部署模式、.NET 运行时、系统与架构、CPU/内存、终端能力及关键目录路径。

### `completion` — Shell 自动补全脚本生成与注册

生成基于 `System.CommandLine` 内置 `[suggest]` 指令的跨平台动态补全脚本（支持子命令、选项、`--conflict`、`--channel`、`--proxy`、`--limit-rate`、`--hash` 以及实时的 `resume` 未完成任务补全）。

#### 方式一：当前终端会话临时生效

```powershell
# PowerShell（Windows / macOS / Linux）
.\SuperDownload.ConsoleApp.exe completion powershell | Out-String | Invoke-Expression
```

```bash
# Bash（Linux / macOS）
eval "$(./SuperDownload.ConsoleApp completion bash --command ./SuperDownload.ConsoleApp)"

# Zsh（macOS / Linux）
eval "$(./SuperDownload.ConsoleApp completion zsh --command ./SuperDownload.ConsoleApp)"

# Fish（Linux / macOS）
./SuperDownload.ConsoleApp completion fish --command ./SuperDownload.ConsoleApp | source
```

#### 方式二：永久注册到 Shell 配置文件（推荐）

将程序目录加入 `PATH`（或使用完整路径，并通过 `--command` 指定别名）后，将对应命令写入配置文件：

- **PowerShell（Windows / macOS / Linux）** — 写入 `$PROFILE`：
  ```powershell
  if (Get-Command SuperDownload.ConsoleApp -ErrorAction SilentlyContinue) {
      SuperDownload.ConsoleApp completion powershell | Out-String | Invoke-Expression
  }
  ```
- **Bash（Linux / macOS）** — 写入 `~/.bashrc`（macOS 登录 Shell 可写入 `~/.bash_profile`）：
  ```bash
  eval "$(SuperDownload.ConsoleApp completion bash)"
  ```
- **Zsh（macOS / Linux）** — 写入 `~/.zshrc`：
  ```zsh
  eval "$(SuperDownload.ConsoleApp completion zsh)"
  ```
- **Fish（Linux / macOS）** — 推荐保存到 `~/.config/fish/completions/` 实现按需懒加载（或将 `... | source` 写入 `~/.config/fish/config.fish`）：
  ```fish
  SuperDownload.ConsoleApp completion fish > ~/.config/fish/completions/SuperDownload.ConsoleApp.fish
  ```

> [!TIP]
> 如果你为可执行文件设置了别名或重命名（例如 `sd`），请在生成时追加 `--command sd`（`-c sd`）。保存配置并重新加载终端后，输入命令并按 **`Tab`** 即可触发自动补全。

---

## 4. 进程退出码

| 退出码 | 名称 | 含义 |
| :--- | :--- | :--- |
| `0` | `Success` | 执行成功（含 `--help` / `--version`）。 |
| `1` | `GeneralFailure` | 常规运行时、网络或更新检查失败。 |
| `2` | `InvalidInput` | CLI 语法错误、选项冲突、无效 URL/哈希/限速值，或配置校验失败。 |
| `3` | `FileSystemOrPermissionError` | 磁盘空间不足、权限受限或编辑器启动失败。 |
| `4` | `IntegrityMismatch` | 断点 HMAC-SHA256 签名或文件哈希校验失败。 |
| `130` | `Cancelled` | 用户或信号取消（`Ctrl+C`）。 |
