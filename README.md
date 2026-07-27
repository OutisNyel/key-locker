# Key Locker

<p align="center">
  <img src="src/KeyLocker/Assets/key-locker.png" alt="Key Locker 图标" width="160">
</p>

Key Locker 是一个仅面向 Windows 10/11 的用户态输入屏蔽工具。进入 Lock
模式后，程序通过低级键盘和鼠标钩子吞掉当前交互式桌面上的输入，但不会覆盖或
截图桌面。输入 `:` 会在当前显示器底部打开一行 Vim 风格命令栏；输入解锁
字符串并按 Enter 即可返回 Normal 模式。

首次运行的默认操作是：

```text
:u<Enter>
```

## 界面预览

![Key Locker 主窗口预览](docs/assets/preview.png)

## 使用

1. 启动 Key Locker。
2. 在 Normal 模式中设置解锁字符串，然后单击“保存配置”。
3. 单击“进入 Lock Mode”。程序窗口会隐藏，原桌面保持可见。
4. 输入 `:` 打开命令栏，输入解锁字符串并按 Enter。

命令栏支持 Backspace 编辑和 Esc 取消。解锁字符串区分大小写，允许 1–64
个可见 ASCII 字符。

## 配置

配置文件位于 `%USERPROFILE%\.key-locker\config.toml`，内容为明文 TOML：

```toml
unlock_string = "u"
```

外部编辑会在下次启动时加载。Lock 模式使用进入锁定时的配置快照，不会在锁定
过程中重新读取文件。

## 安全边界

Key Locker 是当前交互式桌面上的用户态输入屏蔽，不是 Windows 安全锁屏，也
不能替代 `Win+L`：

- 无法拦截 `Ctrl+Alt+Del`、UAC/Winlogon 安全桌面或管理员结束进程。
- 不覆盖其他登录会话、驱动级输入、触摸、手写笔或游戏手柄。
- 进程退出或崩溃时，Windows 会自动移除钩子并恢复输入。
- 配置是明文，默认单字符 `u` 只适合便利性需求，不构成强认证。

忘记解锁字符串时，使用 `Ctrl+Alt+Del` 后注销或重启。

## 构建与测试

```powershell
dotnet test -c Release
dotnet build -c Release
dotnet publish src/KeyLocker/KeyLocker.csproj -c Release -p:PublishProfile=win-x64
```

发布产物位于
`src\KeyLocker\bin\Release\net8.0-windows10.0.19041.0\win-x64\publish`。

## 发布

在 GitHub Actions 中手动运行 `Release` workflow，选择 `main` 分支并输入
`vMAJOR.MINOR.PATCH` 格式的版本号，例如 `v1.0.0`。无需提前创建 Tag。
预发布版本使用 `v1.0.0-beta.1` 之类的后缀，并同时勾选 prerelease。

workflow 会先完成构建、测试、win-x64 发布、ZIP 打包和 SHA-256 校验；全部成功
后才将 Tag 原子创建到本次验证过的提交上，再创建 GitHub Release，并将 ZIP 与
校验和上传到 Releases 页面。
