# InkFlow

一款面向 Windows 10 / Windows 11 教室大屏与笔记本双屏扩展场景的现代电子白板与桌面批注软件。

## 目录分工（人话版）

- `src/InkFlow.Core/`：**大脑层** — 只管纯逻辑和数据（笔迹、多页管理、撤销重做、直线/虚线/箭头/矩形/椭圆计算、JSON 存档），完全不碰界面。
- `src/InkFlow.Platform/`：**系统翻译官** — 专门跟 Windows 打交道（识别有几块屏幕和各自缩放比例、把窗口精准铺满第二块副屏、开启/关闭鼠标穿透、识别红外大屏的手掌橡皮擦）。
- `src/InkFlow.App/`：**界面外壳** — 负责画布显示、浮动工具栏按钮和用户交互。
- `tests/`：**自动质检员** — 每次改完代码自动跑一遍测试，确保核心逻辑没改坏。

## 常用本地命令

```powershell
# 编译整个项目
dotnet build InkFlow.sln

# 运行所有自动质检测试
dotnet test InkFlow.sln

# 启动软件
dotnet run --project src/InkFlow.App/InkFlow.App.csproj
```
