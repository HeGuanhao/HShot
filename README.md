# HShot

Windows 截图工具。单击选择窗口或网页区块，拖动框选任意区域，直接在选区旁标注、复制或保存。给文档配图时，可以按像素宽度，或按厘米和 PPI 导出 PNG。

[**下载 HShot.exe**](https://github.com/HeGuanhao/HShot/releases/latest/download/HShot.exe) · [网页扩展 ZIP](https://github.com/HeGuanhao/HShot/releases/latest/download/HShot-Web.zip) · [版本说明与校验值](https://github.com/HeGuanhao/HShot/releases/latest) · [测试方法](docs/testing.md)

Windows 10 / 11 x64 · .NET Framework 4.8 · 免安装 · 无需管理员权限

![HShot 桌面截图，在选区下方直接使用箭头、文字和矩形工具](docs/images/desktop.png)

## 第一次使用

1. 把 `HShot.exe` 放进一个长期保留、可写的文件夹，双击启动。**只用桌面版，或需要从桌面版解压网页扩展，都只需下载这一个文件。**
2. 按 `Alt + Q`，在目标位置停一下，单击确认。按 `Tab` 或滚动鼠标滚轮切换候选范围，`W` 直接选整个窗口。也可以按住左键拖出选区。
3. 工具栏优先显示在选区下方，靠近屏幕底部时自动避让。选好后按 `Tab` 可换边。用矩形、箭头、画笔、文字、马赛克或实色遮盖标注。
4. 点「尺寸」填写输出宽度，或按下面的版宽方法计算。按 `Enter` 或 `Ctrl + C` 复制，`Ctrl + S` 另存 PNG。工具栏、选框和遮罩不会进入导出图。

关闭主窗口后，HShot 默认留在任务栏通知区域。点小箭头找绿色白字的 **H** 图标。双击打开主界面，右键可截图、改快捷键、检查更新或彻底退出。再次启动程序会唤起已有实例。设置中可关闭常驻，也可选择登录 Windows 时在后台启动。命令行 `HShot.exe --tray` 只启动托盘。

### 快捷键冲突

桌面版在「设置」里录入新组合键。可搭配 Ctrl 或 Alt、Shift 和字母、数字或 F1 到 F11。启动时注册失败会提示并保留托盘截图入口。换键时先申请新键，申请或保存失败都会保留旧键。点「推荐」可试找一个可用组合。也可以直接停用全局快捷键。

Windows 能报告已注册的全局键冲突。某些程序只在前台拦截按键，这种情况可能没有占用提示，换一组按键即可。[Windows 热键说明](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-registerhotkey)

| 操作 | 按键 |
| --- | --- |
| 选好区域后调整边框或移动选区 | `Space`，再拖动。标注跟随原图位置 |
| 矩形、箭头、画笔、文字 | `R`、`A`、`P`、`T` |
| 马赛克、实色黑框 | `M`、`B` |
| 画水平或垂直箭头 | 按住 `Shift` 拖动 |
| 确认文字、换行 | `Enter`、`Shift + Enter` |
| 撤销、重做 | `Ctrl + Z`、`Ctrl + Y` |
| 取消当前输入或截图 | `Esc` 或右键 |

**遮挡敏感信息请用实色黑框并留出边距。** 马赛克仍可能保留可辨认特征。实色遮盖始终在最上层。分享前请检查最终 PNG。

## 截长图

**桌面程序**　框住需要滚动的正文，尽量避开固定侧栏、动画和滚动条。在添加标注前点「长图」或按 `L`。向下缓慢滚动，或点「自动滚动」。自动模式向选区中心的控件发送滚轮消息，应用不响应时可以手动滚动。

观察段数和高度。提示没找到接缝时向上回滚一点，等段数增加后继续。可以撤回最后一段。点「完成」回到同一截图层，滚动预览和标注长图。系统界面、目标窗口变化、重复行、动态内容和滚动跨度过大都可能中断拼接。最小选区 96 × 128 像素。

**网页**　加载扩展后可一键截整页，或选中一个可独立滚动的面板，点「面板长图」。面板要完整显示在当前浏览器里。采集时会滚动该面板，结束后尝试还原原位置。面板最多 60 屏。虚拟列表、滚动吸附、懒加载、浮动标题、无限加载和视频可能导致缺失或重复，请核对预览，必要时分段截取。

## 让网页文字真正变清晰

![网页内选中示例卡片，直接标注并以 1800 像素宽度导出](docs/images/web.png)

1. 打开 HShot 的「网页高清」，点「解压并打开扩展目录」。也可单独下载并解压 `HShot-Web.zip`。
2. 地址栏输入 `chrome://extensions` 或 `edge://extensions`，打开「开发者模式」，点「加载已解压的扩展程序」，选择**包含 manifest.json 的文件夹**。[Chrome 加载说明](https://developer.chrome.com/docs/extensions/get-started/tutorial/hello-world) · [Edge 加载说明](https://learn.microsoft.com/en-us/microsoft-edge/extensions/getting-started/extension-sideloading)
3. 在 HTTP 或 HTTPS 普通网页点击扩展图标或按 `Alt + Shift + H`。这组按键由浏览器管理，可以在 `chrome://extensions/shortcuts` 或 `edge://extensions/shortcuts` 调整。浏览器未分配热键时，扩展图标仍可使用。
4. 单击网页区块或拖动框选。定位时，`Tab` 切换父级区块，`W` 截可见区域，`F` 截整页。点工具栏上的像素宽度，选择倍率或填写版宽、PPI 后点「应用」。可继续标注，完成后复制或下载 PNG。

扩展适用于近期桌面版 Chrome / Edge，要求 Chromium 120 或以上。**浏览器会显示调试提示**，这是调用浏览器重新绘制网页所需的权限。只在主动操作的标签页采集，复制、下载、取消、页面跳转或闲置超时后断开。再次点击扩展图标也可结束。浏览器内部页、扩展商店、内置 PDF 查看器及受策略限制的页面请使用桌面版。部分网页不允许写剪贴板，可改用下载。

## 给 WPS 文档配图

文档中计划放 **15 厘米**宽、目标 **300 PPI** 的图，建议宽度为 `ceil(15 ÷ 2.54 × 300) = 1772` 像素。高度按比例计算。试试[实际导出的 1772 × 591 示例 PNG](docs/images/sample-300ppi.png)。

| 来源 | 影响清晰度的因素 |
| --- | --- |
| 网页扩展 | 以 CSS 像素为基准重绘文字、矢量图和布局。默认尽量按 2 倍或当前更高的像素密度绘制。原始位图、视频和低分辨率画布受源像素限制。 |
| 矢量 PDF | 从主界面打开 PDF，裁出所需区域，右侧设置目标宽度。直接从 PDF 源页重新绘制。扫描图片仍受原图限制。 |
| 普通窗口或图片 | 保存屏幕物理像素。放大底图使用插值，新增标注按输出分辨率绘制。可先在原应用内放大内容再截。 |

下图左右同样宽，分别来自普通截图放大和网页重新绘制。

![相同输出尺寸下，插值放大和重新绘制的等大局部](docs/images/redraw.png)

建议先保存 PNG，再通过 WPS「插入图片」放进文档，设置相同版宽后比较。WPS 文字可检查「文件 → 选项 → 常规与保存 → 不压缩文件中的图像」。不同版本入口可能不同。另存后和导出 PDF 后都值得看一遍。[WPS 官方说明](https://help.wps.cn/c/docs-cjwt/2114920569643720706)

## 更新与隐私

- 默认启动后及运行中每 12 小时检查一次本仓库 GitHub Releases 的正式版。自动下载到内存，校验通过后可立即重启，也可等真正退出程序时替换。关闭到托盘不等于退出。设置里可关闭自动更新。无法联网时仍可截图。
- 更新只接受指定仓库的新版 `HShot.exe`，检查 HTTPS 地址、大小、GitHub 提供的 SHA-256、程序集名称、平台和版本。更新成功后旁边保留 `.previous` 备份。程序未做商业代码签名，文件摘要用于校验完整性。只读目录请手动下载更新。
- 用桌面版解压过的网页扩展会在自动升级后刷新文件，浏览器里仍需点「重新加载」。单独下载的 ZIP 需自行替换。HShot 不会自行安装浏览器扩展。
- 图片、PDF 和标注在本机处理，不上传截图，不自动保存截图历史。设置及可选的扩展文件位于 `%LOCALAPPDATA%\HShot`。只有主动启用开机启动才会写入当前用户的启动项。系统剪贴板和其他应用如何处理复制内容取决于各自设置。
- 扩展申请 `activeTab`、`scripting`、`debugger`、`clipboardWrite`。无常驻站点授权。调试权限本身能力较强，请只加载可信的扩展文件。[调试接口](https://developer.chrome.com/docs/extensions/reference/api/debugger) · [当前标签页授权](https://developer.chrome.com/docs/extensions/develop/concepts/activeTab)

## 构建

在 64 位 Windows 上安装 .NET Framework 4.8 和 Windows 10 / 11 SDK。使用系统 C# 编译器，不需要 NuGet。

```powershell
git clone https://github.com/HeGuanhao/HShot.git
Set-Location HShot
.\build.ps1 -Test
.\build\HShot.exe
```

`.\build.ps1` 可只生成发布文件。SDK 位于非标准目录时通过 `-WindowsMetadata` 指定 `Windows.winmd` 的完整路径。位图、虚拟桌面和导出图单边最多 16384 像素，总计最多 3200 万像素。打开文件上限 100 MB。支持 PNG、JPEG、BMP、TIFF 首帧和 PDF 单页。参见[技术说明](docs/plan.md)和[测试与发布](docs/testing.md)。
