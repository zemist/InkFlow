<p align="center">
  <img src="src/InkFlow.App/Assets/InkFlow.png" alt="InkFlow Logo" width="96" height="96" />
</p>

<h1 align="center">InkFlow</h1>

<p align="center">
  面向 Windows 10 教室电子白板与 Windows 11 笔记本扩展副屏的现代电子白板与桌面批注软件（.NET 10 WPF）
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet" alt=".NET 10" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6?logo=windows" alt="Windows 10/11" />
  <img src="https://img.shields.io/badge/License-GPL--3.0-blue" alt="GPL-3.0 License" />
</p>

---

## 核心特性

- **双窗体低打扰设计**：默认启动进入桌面穿透模式；悬浮工具栏始终置顶可点，画笔/橡皮/激光/图形子面板支持拖动与原地开关固定，首次弹出零闪屏；「更多」采用触控友好的两级菜单并内置手动 GitHub Releases 检查更新与绿色单文件一键原地升级。
- **物理课堂顺手交互**：
  - 流畅低延迟画笔、荧光笔、点擦/范围擦与丝滑 Bezier 激光笔；清屏仅清笔迹、自动保留已插入题图；
  - 支持白板双指自由拖动平移（与工具栏单指平移按钮各自独立开关并记忆偏好）；
  - 自由套索选区（实时高亮）与顶置可拖拽旋转磁吸手柄（`0°/30°/45°/60°/90°/...`，按 `Alt` 取消磁吸）；
  - 常用几何与物理教学图形库，支持 `Shift` 方向对齐、图标网格选择与「我的图案」收藏复用；
  - 针对教室触控大屏与白板笔优化的触摸滚动（菜单与列表均支持手指/触控笔直接竖向滑动）。
- **WPS 课件放映联动**：自动识别 WPS 放映并在右侧中间提供竖排悬浮翻页条（可拖动记忆位置），按页隔离批注笔迹，不抢占课件焦点。
- **画布图片层与 Seafile 云同步**：
  - 独立画布图片层（位于纸张之上、笔迹之下），支持拖拽、缩放、旋转与撤销重做；
  - 统一云相册（支持 Seafile HTTPS 与本机文件夹浏览、分页与一键插入新白板页）；
  - 个人图案库 Seafile 读写自动同步（专属 `/InkFlow/Gallery/v1/` 隔离目录、Windows DPAPI 本地加密凭据、原子待同步队列与逐字节冲突保护）。

---

## 三层目录分工

- `src/InkFlow.Core/`：**领域核心（纯 `net10.0`，零 WPF 依赖）** — 笔迹与图片数据模型、多页管理、撤销重做、图形生成、套索变换、JSON 编解码与 Seafile 协议客户端。
- `src/InkFlow.Platform/`：**Windows 平台层（`net10.0-windows`，无 XAML）** — 多屏 DPI 坐标与窗口置顶/穿透、红外触控分类、WPS 放映监听、DPAPI 凭据存储与图案同步引擎。
- `src/InkFlow.App/`：**WPF 表现层** — 全屏画布、悬浮工具栏、可固定子面板、云相册窗口、竖排翻页条与触摸交互控件。
- `tests/`：覆盖 Core / Platform / App 三层的 450+ 条自动化测试（全部使用本地模拟服务器与临时目录）。

---

## 常用操作提示

- 点工具栏的**「穿透」**或按 `Esc`，即可直接操作桌面或课件，浮动栏仍随时可点。
- 画直线、虚线或箭头时按住 **`Shift`**，可沿水平、垂直或 45° 方向对齐。
- 在**「更多 → 投射屏幕」**中选择副屏，画布和浮动栏会一起切过去；刚接上投影可点「重新检测显示器」。
- 用「选择」自由圈住笔迹，点**「存为图案」**并命名；在「图形 → 我的图案」右键或长按即可插入、重命名、删除或重试同步。
- 按 **`Ctrl + Z`** 撤销，按 **`Ctrl + Y`** 重做。

---

## Seafile 跨设备同步说明

未连接时，收藏的图案保存在本机。首次在「更多 → Seafile 连接设置」连接 HTTPS 资料库（具备读写权限的 API 令牌）后，InkFlow 会自动把本机已有图案安全上传到 `/InkFlow/Gallery/v1/`：

1. 在公用/教室电脑上建议保持「记住连接」未勾选。
2. 在另一台电脑连接同一资料库，打开「图形 → 我的图案」即可自动刷新同步；重命名和删除云端图案会同步到其他设备，已贴在画布上的笔迹不受影响。
3. 断网或同步失败时图案会保留在本地待同步队列并显示「待同步」角标，网络恢复后自动核对或右键「重试同步」；遇到内容冲突时绝不静默覆盖。
4. 「更多 → 云相册」也支持切换本机文件夹浏览照片；切换到本机文件夹会自动断开 Seafile 连接，图案库随之切回本机。

---

## 本地构建、测试与打包

```powershell
# 编译 Release 版本
dotnet build InkFlow.sln -c Release

# 运行全套自动化测试
dotnet test InkFlow.sln -c Release --no-build

# 启动开发运行
dotnet run --project src/InkFlow.App/InkFlow.App.csproj

# 打包 Win10/11 免安装单文件绿色版（拷进 U 盘到教室电脑双击即用）
dotnet publish src/InkFlow.App/InkFlow.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false -o publish/InkFlow-win-x64
```

### GitHub Actions 云端自动构建与发布
- 每次推送到 `main`：云端自动编译、跑完所有单元测试，并在 Actions 产物中生成绿色单文件包 `InkFlow-win-x64-portable`；
- 推送版本标签（例如 `git tag v1.0.0 && git push origin v1.0.0`）：云端额外自动创建对应的 **GitHub Release** 并附上绿色单文件下载包。

---

## 开源协议

本项目采用 **[GNU General Public License v3.0 (GPL-3.0)](LICENSE)** 协议开源：你可以自由免费使用、学习、修改与分发本软件；如果你基于本项目修改并对外发布衍生作品，请同样在 GPL-3.0 协议下公开相应源代码。

## 致谢

交互灵感参考了开源项目 [Ink-Canvas-Ultra](https://github.com/muqiu-pika/Ink-Canvas-Ultra)，整体架构与代码基于 .NET 10 WPF 从零完全重写。
