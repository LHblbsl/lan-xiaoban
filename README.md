# lan-xiaoban · 蓝小板独立白板

蓝小板生态的独立白板：一个只做白板的独立 WPF 程序，与正式蓝小板数据、设置、开机自启动、更新通道完全隔离。支持**绿色免安装版**和独立安装版。

## 在线体验（腾讯云静态托管）

浏览器直接打开，不需要安装：[lan-xiaoban 在线体验](https://late-possum-d6g74tum9310c6cd3-1338053065.tcloudbaseapp.com/lan-xiaoban/)

在线版基于白板内置网页，数据保存在浏览器本地；截图/录音反馈、社区、开机自启、.lan 关联等由桌面版提供。

## 下载

到 [Releases](https://github.com/LHblbsl/lan-xiaoban/releases/latest) 下载：

- **绿色版**：`SideDockWhiteboard-Portable-*.zip` — 解压到任意目录，双击 `SideDockWhiteboard.exe`。首次启动会询问是否开机自启、是否关联 `.lan`，并选择进入新手引导或直接进白板。作品/设置/WebView2 数据都在同目录 `Data`，整个文件夹可搬走。
- **安装版**：`SideDockWhiteboardSetup-*.exe` — 默认安装到 `C:\Program Files\SideDockWhiteboard`，可选安装位置，支持 `.lan` 文件关联、卸载与独立更新。
- **源码快照**：`SideDockWhiteboard-Source-*.zip`。

> 当前安装包未做商业代码签名，Windows SmartScreen 可能提示未知发布者；请只从本仓库 Releases 下载。若被聊天/自动化工具以低权限启动，安装器会提示从资源管理器右键“以管理员身份运行”。

## 功能

- 独立数据目录、注册表身份、自启动项 `SideDockWhiteboard`、Uninstall 项和云通道；不读写正式蓝小板的画板。
- 白板绘图/分页/立体几何颜色自适应/页面时间戳/定期清理/退出即清除，保留悬浮工具条并隐藏视频展台入口。
- 托盘用白板图标，只有：打开白板、打开主设置、反馈、退出白板。
- 主设置：开机自启动、.lan 关联、悬浮工具条大小/透明度、独立更新、恢复出厂、卸载（绿色版禁用卸载）。
- 用户反馈：可写文字、选择图片、Ctrl+V 粘贴剪贴板截图、录音 40 秒并试听；上传到独立白板云端。管理后台可查看附件并回复，用户端同步看到。
- 白板社区：默认消息先给管理员看，不直接公开；后台可设默认公开、逐条公开/隐藏/删除、关社区、发公告；原子限流按设备和 IP 同时限制消息/反馈频率。
- 独立更新：只读取白板自己的 `wb_releases`，下载后校验 SHA256，再交给独立安装器替换程序文件。
- `.lan`：安装版/绿色版都可登记当前用户关联，双击由独立白板导入；已开着时交给现有实例。
- 扩展：`Modules` 目录 + `IWhiteboardStandaloneModule` 扩展接口，为后续「超级蓝小板」预留（当前不附带扩展模块）。

## 仓库结构

| 路径 | 内容 |
|---|---|
| `SideDock.Whiteboard.Standalone/` | 独立 WPF 宿主、设置、反馈/录音、独立云客户端、便携首启、.lan 关联、模块扩展接口 |
| `SideDock.Whiteboard.Setup/` | 独立安装器（net48 WPF，动画界面、安装/升级、卸载注册、快捷方式、文件关联） |
| `whiteboard-cloud/` | 白板专属 CloudBase 云函数（Node 18，零第三方依赖）、`schema.sql`、单元测试 |
| `whiteboard-admin/` | 独立管理后台与本地启动器（**不包含管理员口令**） |
| `docs/交付与云端说明.md` | 安装/绿色版/云端/更新/管理后台说明 |
| `make-whiteboard-standalone.ps1` | 发布绿色版和安装包的构建脚本 |

## 构建

本仓库是独立白板的**新增源码**，复用工作区同级的蓝小板宿主与白板功能源码。构建时目录结构应为：

```
VoiceAssistant/
  SideDock/                         # 现有主程序源码
  SideDock.Feature.Board/           # 现有白板功能源码
  Shared/                           # 现有共享源码
  lan-xiaoban/                      # 本仓库
```

在 Windows PowerShell 5.1/7 执行（需 .NET SDK 8；安装器目标为 .NET Framework 4.8；建议 PowerShell 5.1 能正常读取带 BOM 的脚本）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\make-whiteboard-standalone.ps1 -Version 1.0.3
```

脚本会自包含发布（win-x64）、裁掉展台/主程序无关资源、生成 `dist-whiteboard\` 下的安装版和绿色版。

### 对现有基础项目的必要改动

独立宿主通过环境变量 `SIDEBOARD_DATA_DIR` / `SIDEBOARD_STANDALONE=1` / `SIDEBOARD_SKIP_GUIDE` 让现有 SideDock/Board 代码使用独立数据目录、自启动值和跳过引导；同时给 `AppSettings` 增加 `ToolbarOpacity`，白板工具条读取它并隐藏展台按钮，`BoardImageInbox` 与临时文件路径改用独立数据目录。请把这些改动同步进用于构建的 `SideDock` / `Shared` / `SideDock.Feature.Board` 源码。

## 云端

已部署的独立功能区（与正式蓝小板的表完全分开）：

- 公网接口：`https://late-possum-d6g74tum9310c6cd3-1338053065.ap-shanghai.app.tcloudbase.com/whiteboard`
- 数据表：`wb_devices, wb_feedback, wb_feedback_media, wb_replies, wb_chat_messages, wb_announcements, wb_settings, wb_releases, wb_rate` + `wb_take_rate` / `wb_take_rate_many` 限流函数（改动 schema 后需重新执行 `whiteboard-cloud/schema.sql`）。
- **管理员口令不在仓库、不在客户端、不在发布包中**。部署时由云函数环境变量 `WB_ADMIN_TOKEN` 注入；`WB_CLIENT_TOKEN` 是客户端公开口令，只能调用用户动作，不能调用任何 `admin.*`。
- 部署前请阅读 `whiteboard-cloud/env.example.txt` 与 `docs/交付与云端说明.md`，不要把真实密钥提交到仓库。

## 许可

当前为首次公测源码，未附加开源许可证；保留所有权利。第三方运行时/组件遵循各自许可。