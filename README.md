# PeriphGauge · 外设电量

在 Windows 任务栏或桌面上的黑色胶囊里查看键盘、鼠标、耳机和手柄上报的电量。每次刷新都会同时检查蓝牙和 USB 上的接收器或手柄接口。切换连接方式后，下一次刷新会自动更新列表。

<p>
  <img src="docs/widget-compact.png" width="192" align="middle" alt="收起的黑色胶囊，键盘电量 84%，鼠标电量 16%" />
  <img src="docs/widget.png" width="271" align="middle" alt="展开后，键盘标记为蓝牙，鼠标标记为 2.4 GHz 接收器" />
  <img src="docs/widget-docked.png" width="24" align="middle" alt="停靠在右侧时只显示一个朝左的黑色把手" />
</p>

## 下载与使用

1. 下载 [PeriphGauge-win-x64.exe](https://github.com/aliealielie/PeriphGauge/releases/latest/download/PeriphGauge-win-x64.exe)，双击运行。便携版已包含 .NET 运行时，使用普通用户权限即可。
2. 托盘数字显示本次读到的最低电量。鼠标悬停可查看设备与连接方式，点击图标可展开完整面板。如果图标在任务栏的 `^` 菜单里，可以将它拖到时钟旁。
3. 电量每分钟刷新一次，电脑唤醒、解锁或插拔设备/开关无线外设后也会立即刷新。看到「—」、灰色的「上次」读数或「读取失败」时，点开胶囊或从侧边展开即可重新读取。面板和托盘菜单都可以手动刷新。关闭面板后程序继续在托盘运行，右键托盘图标可退出。

<img src="docs/preview.png" width="350" alt="托盘面板示例，按蓝牙和 2.4 GHz 接收器分组" />

上图均为使用示例数据的程序界面。设计稿见[悬浮窗](docs/island-design.png)和[托盘面板](docs/panel-design.png)。

## 桌面悬浮窗与启动选项

打开面板右上角的「更多选项」，或右键点击托盘图标，即可使用以下功能。

- 勾选 **显示桌面悬浮窗** 后，胶囊最多显示两台设备；当前电量在 20% 及以下的低电量设备会优先展示，其余情况优先给键盘、鼠标各留一个位置，同类设备优先显示本次读到电量的设备。展开后可看全部接口，包括手柄和仍插着的接收器。白色图标外的圆环表示剩余电量，20% 及以下用红色，超过 20% 用绿色。灰色空环和「—」表示尚未读到电量。
- 点击胶囊查看所有设备和连接方式，点向上箭头收起。拖动可调整位置。勾选 **悬浮窗置顶** 后，胶囊会显示在普通窗口上方。
- 将胶囊或展开的悬浮窗拖到屏幕左边或右边，松手后只留一个黑色小把手。也可以点击展开面板顶部的 **收到侧边** 按钮，停靠到较近的一侧。点击把手上的箭头即可恢复。重新启动程序后，悬浮窗会记住停靠的边和高度。
- 勾选 **开机自启动** 后，程序会在登录 Windows 时进入托盘。上次已开启的悬浮窗会恢复到原来的位置，并沿用置顶和展开设置。若想在登录后自己打开悬浮窗，取消勾选「显示桌面悬浮窗」即可。
- **低电量提醒** 默认开启。设备已确认的电量从高于 20% 降到 20% 或以下时，程序会发送一次 Windows 通知。在持续跟踪这台设备期间，电量要先恢复到 25% 或以上，再降到 20% 或以下，才会再次提醒。首次读到低电量和历史读数都不会触发通知。开关会记住你的选择。
- 点击 **创建桌面快捷方式**，即可通过桌面上的「外设电量」图标打开面板。

快捷方式指向当前便携版文件。移动 EXE 后，可在新位置重新创建桌面快捷方式，并重新启用自启动。

## 设备兼容性

| 连接方式 | 如何读取电量 |
| --- | --- |
| 蓝牙 | 读取 Windows 提供的电量属性，支持标准 BLE 电量服务。是否显示百分比取决于设备上报。 |
| 2.4 GHz 接收器 | 已实测迈从 A5（`2023:F013`）和 K99 所用的 Compx 接收器（`05AC:024F`）。A5 明确上报正在充电时显示「充电中」。Compx 接收器不同固件的充电标记含义不同，目前只显示电量。部分其他接收器可被发现，能否读取电量取决于其协议。 |
| 接收器 / USB | 支持使用实体 USB 接口和 Xbox 360 兼容驱动的手柄。接收器与 USB 线直连可能共用驱动标识。Windows 提供电量百分比时会显示当前值。 |
| 飞智黑武士 3 Pro · 2.4 GHz | 蓝灯 DInput 直接读取接收器。白灯 XInput 可读取飞智空间站 4 后台上报的档位。两种模式均已在固件 6.7.5.1 上实测，界面按五格显示。 |

黑武士 3 Pro 的背部拨杆在接收器位置时，长按正面的 FN（○）+ A 可切到蓝灯，长按 FN（○）+ X 可回到白灯。两种模式都通过同一个接收器连接，程序会自动识别。蓝灯下可在空间站关闭时读取电量。实机读到 3/5 格，对应约 60%，托盘排序和圆环按这个比例计算。充电状态目前只通过模拟回包验证。切换到蓝牙后，程序自动查询蓝牙设备上报的电量。[飞智手册](https://tencent-bbs.cdn.flydigi.com/flydigi/pdf/Vader3_usermanual.pdf)

白灯模式已在飞智空间站 4.2.3.1 上实测。只要其后台服务运行，退出空间站前台后，PeriphGauge 会自动读取档位，并标注「空间站 4 上报」。官方界面可能独占查询通道。如果显示「空间站 4 通道忙」，从空间站托盘菜单退出前台即可，PeriphGauge 会在下次刷新尝试读取。设备报告没有硬件采样时间，显示的是空间站本轮提供的档位。

只有空间站 3.4.9.5 时，后台服务提供的是缓存百分比。面板和悬浮窗用灰色标注「空间站上次上报」，收到 0% 时标为「空间站上报待确认」。这些读数不参与托盘最低值及低电提醒。

切到蓝牙后，已连接的蓝牙设备会出现在「蓝牙」组。仍插在电脑上的接收器也可能留在展开列表里；「接收器未上报电量」表示本轮只识别到接口。收起的胶囊会优先显示同类设备的新读数；已连接的蓝牙设备也优先于只有历史电量的接收器。

同一设备的电量一次变化达到 10 个百分点时（按 5 格上报的手柄相邻 1 格直接更新，跨 2 格及以上才触发复读），程序只复读这台设备，其他设备先显示本轮读数。两次新读数相差不超过 2 个百分点，或复读值回到原电量附近时，界面采用复读值。其余情况保留上次确认的读数，并标出时间。

设备仍能识别但暂时读不到电量时，界面用灰色显示最近 10 分钟内确认过的电量，标明「上次」和读取时间。Windows 蓝牙查询超时或失败时，暂时找不到的蓝牙设备也沿用这条规则。完整扫描确认设备离线后即移除，退出程序会清空历史。设备在线且没有近期读数时显示「—」。目前提供 Windows 11 x64 便携版。

<img src="docs/widget-reading.png" width="192" alt="示例：键盘上次在 08:30 读到 80%，鼠标当前为 46% 且正在充电" />

程序在本机读取设备信息和电量，无联网依赖。

## 从源码构建

在 Windows 上安装 .NET 10 SDK，在仓库目录运行：

```powershell
dotnet run --project PeriphGauge.csproj
dotnet publish PeriphGauge.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o release
```

把 `release/PeriphGauge.exe` 改名为 `PeriphGauge-win-x64.exe` 即为发布文件。传入 `--preview` 可打开带示例数据的面板。

使用 `pwsh -NoProfile -File tools/VerifyAll.ps1` 可自动定位本机 .NET 10 SDK、编译 Release 并一次跑完全部 7 项离线与界面回归测试（加上 `-IncludeExeSmoke` 可顺带运行 `tools/Smoke.ps1` 检查打包后的便携版）。

运行 `pwsh -File tools/BatteryHistorySmoke.ps1` 可验证跳数复读、历史读数过期和低电量提醒阈值。构建后用 `pwsh -File tools/BatteryReaderRecheckSmoke.ps1` 检查按设备复读。运行 `pwsh -File tools/ReceiverBatterySmoke.ps1` 可验证接收器回包解析。这三项检查无需连接外设。

构建后运行 `pwsh -File tools/GamepadSmoke.ps1` 可检查实体 USB 手柄识别和双模设备的类别判断。`WidgetCloseSmoke.ps1` 也会检查蓝牙与接收器之间切换后胶囊显示的设备和电量。

使用 `--diagnose` 检查飞智手柄时，`BatteryLevel` 表示档位，满格为 5。`BatteryLevelSource` 标记来自接收器 HID 或空间站 4。按档位上报时，`Percent` 为空。`StationLastPercent` 是空间站 3 保存的值。构建后可运行 `pwsh -File tools/FlydigiStation4Smoke.ps1` 和 `pwsh -File tools/FlydigiStation3Smoke.ps1` 离线检查报告解码。

## 参考项目与协议

- [Bluetooth Battery Monitor](https://github.com/jeremygold02/bluetooth-battery-monitor) 的托盘交互及蓝牙电量读取思路。
- [A5 Web Driver](https://github.com/z750sasr/mchose-a5-pro-max-web-driver) 和 [mchose-hid-bridge](https://github.com/arutkowski00/mchose-hid-bridge) 的迈从接收器协议资料。
- 飞智接收器的[设备信息报告](https://github.com/uiltonlopes/flydigi-space-station-mac/blob/649b9f36cbba80deb7e7ac11309615d44f382a8e/docs/spacestation4-analysis.md#L121)和[电量档位说明](https://github.com/mkaliaha/openflydigi/blob/main/docs/device-settings.md#battery-a-05-level-and-no-finer-figure)。
- [flydigi-battery](https://github.com/wutong233/flydigi-battery/blob/c1afd9bf2de713d1d9d1e8f5c1f8192dc737cdab/docs/protocol.md) 的空间站 4 本地设备报告协议。

项目使用 [MIT 许可证](LICENSE)。便携版随附 .NET 运行时和 [HidSharp 的许可声明](HidSharp-LICENSE.txt)。
