# InkFlow

一款面向 Windows 10 教室电子白板与 Windows 11 笔记本扩展副屏场景的现代电子白板与桌面批注软件。

## 目录分工（人话版）

- `src/InkFlow.Core/`：**大脑室** — 只管笔迹数据、多页管理、撤销重做、直线/虚线/箭头/矩形/椭圆计算、JSON 存档，完全不碰界面。
- `src/InkFlow.Platform/`：**Windows 翻译室** — 专门跟 Windows 打交道（识别主屏和副屏、把窗口精准铺满第二块白板屏、开关鼠标穿透、防止工具栏跑出屏幕、识别红外大屏手掌擦）。
- `src/InkFlow.App/`：**界面外壳** — 双窗口协作设计（全屏画布窗 + 始终可点的浮动工具栏），支持透明批注、多页白板、切副屏、图形拖拽预览、保存/打开和导出 PNG。
- `tests/`：**自动质检室** — 138 项自动化测试，每次改完代码自动验收。

## 常用操作提示

- **鼠标穿透**：点工具栏最左侧“穿透”按钮（或按 `Esc`），即可直接点击背后的桌面或 PPT，浮动栏仍随时可点。
- **直线 / 横线对齐**：选中“图形”里的直线、虚线或箭头，拖动时按住 `Shift` 可精准水平 / 垂直 / 45° 对齐。
- **切到教室第二块白板屏**：点工具栏右侧“屏幕”按钮，直接选择副屏，画布和浮动栏会自动一起切过去。
- **快捷键**：`Ctrl + Z` 撤销、`Ctrl + Y` 重做、`Esc` 切换鼠标穿透。

## 本地运行与打包命令

```powershell
# 启动软件
dotnet run --project src/InkFlow.App/InkFlow.App.csproj

# 编译并跑全部自动质检
dotnet build InkFlow.sln
dotnet test InkFlow.sln

# 打包 Win10/11 免安装单文件绿色版（拷进 U 盘到教室电脑双击即用）
dotnet publish src/InkFlow.App/InkFlow.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish/InkFlow-win-x64
```
