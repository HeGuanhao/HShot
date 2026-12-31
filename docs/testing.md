# 测试与发布

## 桌面版

```powershell
.\build.ps1 -Test
```

在 64 位 Windows 上用系统 .NET Framework 4.8 编译器和 Windows 10 / 11 SDK 构建。测试使用合成图像、内置 PDF、内存剪贴板对象和隐藏的 WPF 窗口。两个临时窗口会短暂注册可用的测试组合键，结束时释放。不会采集用户桌面，也不会改写系统剪贴板或开机启动项。

- 尺寸、反向拖框、裁剪、撤销、遮盖、中文与 PDF 选区重绘。
- 窗口和控件候选层级、负坐标、靠边工具栏、标注后调整区域。直接比较导出像素，确认边框、按钮、遮罩没有混入。
- 固定页眉页脚、向下移动、重复行、空白、向上滚动、撤回一段和接缝逐像素对照。
- 快捷键冲突、保存设置失败回滚、热键资源释放、桌面版与网页包一致性。
- 正式版筛选、限制下载主机、损坏文件拒绝更新、版本校验。在单独目录中启动测试程序副本，让它在运行时替换自身，核对新版和旧版备份。

额外的窗口测试需要桌面会话。第一个命令短暂创建托盘图标、设置窗口和模拟截图层。第二个命令显示程序生成的滚动测试窗口，验证真实输入框和滚轮消息。测试窗口被其他窗口遮挡时，先验证拒绝屏幕采样，再用测试窗口自己的 `DrawToBitmap` 渲染，日志会明确标出输入来源。滚动帧仅在内存中比较。

```powershell
.\build\HShot.Tests.exe --native
.\build\HShot.Tests.exe --scroll-window
```

## Chrome / Edge

浏览器测试需要 Node.js、Playwright 和 pngjs。依赖仅供测试使用。下面的命令将依赖装在忽略提交的 `build` 目录中。

```powershell
npm.cmd install --prefix .\build\web-tools --no-save playwright pngjs
$env:NODE_PATH = (Resolve-Path .\build\web-tools\node_modules).Path
$env:HSHOT_BROWSER = "msedge"
node tests\web-tests.cjs
.\build\web-tools\node_modules\.bin\playwright.cmd install chromium --no-shell
$env:HSHOT_BROWSER = "chromium"
node tests\web-tests.cjs
```

使用独立浏览器配置和 `tests/web-page.html` 的回环地址。无头测试无法实际点击浏览器工具栏，所以只给 `build/test-web` 下的临时副本添加回环主机授权，再调用与正式版相同的扩展入口。发布包不含测试授权。扩展的调试连接、DOM 选区、点击、标注、重新绘制、文件下载和 PNG 解码均使用真实浏览器。浏览器通知栏的用户取消事件由测试显式触发清理处理函数。若本机品牌浏览器不支持命令行加载扩展，可使用 Playwright 自带的 Chromium。

- 在 1、1.25、1.5、2 四档原生设备缩放下测量输出像素与 PNG 密度。避免用另一个调试会话模拟尺寸造成视口变化。
- 同一张 900 × 300 CSS 像素的卡片导出 1800 × 600，再与独立浏览器按原生双倍像素绘制的结果比较。
- 点击选取、反向拖框、工具栏换边、标注、实色遮盖、撤销重做、整页头尾、滚动面板六段接缝和位置还原。
- 页面跳转、再次点击扩展和撤销调试连接后的清理。测试仅下载到本机，不写用户剪贴板。

## 手工复核

1. 在 Chrome 或 Edge 的扩展管理页加载正式 ZIP 解压目录。用图标和快捷键各启动一次，在不同缩放的主副屏上框选。受管浏览器的策略可能限制调试权限。
2. 在 WPS 同一文档中，分别粘贴和插入[示例 PNG](images/sample-300ppi.png)，将版宽都调为 15 厘米。检查保存后文档内嵌图片像素及导出 PDF 的清晰度。
3. 切换不同应用，测试长图模式的手动滚动和自动滚动，观察靠近底部的小位移、系统遮挡及窗口变化提示。

## 发布约定

1. 同步 `src/AssemblyInfo.cs`、`src/app.manifest` 和 `extension/manifest.json` 的版本。程序集第四段为 0。
2. 执行构建和测试。确认 `build/HShot.exe`、`build/HShot-Web.zip`、`build/SHA256SUMS.txt` 都来自同一次构建。公开仓库只提交源码、文档和合成示例图。
3. 为验证过的提交创建 `vX.Y.Z` 标签，向本仓库 GitHub Releases 上传三个附件后发布正式版。保留文件名和 GitHub 自动生成的 SHA-256，更新器会检查两者。草稿和预发布版不参与自动更新。
4. 在发布使用的那份构建目录中执行 `.\build\HShot.Tests.exe --published`。该命令从公开渠道用实际更新代码下载新版到内存，与本地发布文件逐字节比较，然后确认当前版本不会重复更新。此检查不会安装或运行下载的程序。
