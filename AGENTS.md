# 在这份代码上工作

给 AI 助手看的说明，人也可以看。三份文档各管一件事：

- `README.md`：它是什么、怎么用、怎么构建（给用的人）
- `AGENTS.md`（本文件）：改代码之前必须知道的事——硬约束、目录、命令、测试的规矩、踩过的坑
- `DEVLOG.md`：做过什么、为什么这样做、量出来的数字、还没验证的东西

动手之前把本文件读完。维护这个项目的人不是开发者，只是用这个程序：向他汇报用平实的中文，说清楚做了什么、量到了什么、哪些没有验证。

## 它是什么

Windows 上的 macOS 风格桌面：玻璃程序坞、自己的桌面（盖住 Windows 桌面图标的一层壁纸）、两张小组件卡片（世界时钟、日历）。一个 C# 进程（.NET 10，自包含、单文件，裁剪后约 12 MB），Win32 分层窗口加 GDI+ 自己画，不用 WPF / WinForms / WebView，不用 GPU。唯一的 NuGet 依赖是 `System.Drawing.Common`。

做它的目标只有一句话：挂着也感觉不到它存在。

## 硬约束

任何改动都不能破下面这些。拿不准就先量（`tools\measure-idle.ps1`，任务管理器里的提交内存）。

- **空闲 CPU ≈ 0。** 安静的时候没有定时器、没有唤醒。动画只在动的时候跑（`Dock/FramePump.cs`）；卡片每分钟看一次；要等一会儿的事用一次性定时器，用完就停；热路径不写日志。
- **内存小。** 提交内存约 20–35 MB（12-20 在 125% 缩放、小壁纸下量的；12-21 在 200% 缩放、4K 壁纸下实测 82–86 MB，GC 堆只有 0.6 MB，其余是壁纸、桌面窗口、玻璃底图这几张位图，见 DEVLOG 12-21 下午；12-23 用 `tools\mem-map.ps1 -ProcessId` 量刚启动的实例：提交私有 88 MB、475 块里最大一块 4 MB，没有单个大分配，和上面同量级——跑了两天的实例到 147 MB 的情况没复现）。位图用完就放；面板关闭之后、系统事件（锁屏、通知、电源、显示变化）之后整理一次内存；不留常驻的大图。
- **不抢焦点。** 从不从正在使用的窗口那里拿键盘焦点。只有两个搜索框例外：“添加应用”面板的那个（点进去才拿，点到别处就还回去）和“文件”面板的那个（面板打开时拿一次，面板关掉时还回去）；别的窗口都不激活；自己的桌面只在焦点没有窗口要的时候才接过来。
- **不装全局钩子，不替换外壳。** 不往别的进程里注入代码（监听运行中的应用用的是进程外的 WinEvent 钩子，见 `Items/RunningApps.cs`），不动 explorer.exe。
- **不联网。** 代码里没有任何网络调用，没有更新检查。
- **单进程、一个托盘图标。** 已经在运行时再启动一次，只是让程序坞跳出来（`Program.cs` 里的互斥量）。
- **发布物是一个 exe。** 双击就跑，不用装运行时。新加依赖、反射、新的序列化类型，都要过裁剪（`PublishTrimmed`）这一关：发布之后一定把 `dist\DayouDock.exe` 真的启动一遍。

会动的系统设置只有两项，都能在菜单里改回：Windows 任务栏的自动隐藏（启动时默认打开）和开机自启（默认关闭）。另外在当前用户的开始菜单和桌面上各放一个快捷方式（桌面那个被自己的桌面盖着，程序坞没跑的时候才看得见，正是要用它的时候）。除此之外不改任何系统设置，也不需要管理员权限。

## 目录

```
src/DayouDock/
  Program.cs              入口：先看是不是开发辅助命令，再启动；单实例
  Diagnostics.cs          开发辅助：向运行中的程序坞要一张画面、发合成的鼠标键盘消息
  Config/AppConfig.cs     配置（config.json，每次保存留一份上一次的）、配置自检
  Dock/DockApp.cs         程序坞本体：布局、放大动画、拖动、菜单与命令、消息的处理（最大的一个文件）
  Dock/DockItem.cs        一个图标：启动什么、是否在运行、动画状态；刚从程序坞点出去的是哪个进程
  Dock/DockMetrics.cs     一切尺寸都由 DPI 和设置算出来
  Dock/FramePump.cs       动画的节拍：跟着垂直同步，停下来时线程睡着、不占 CPU
  Dock/AppPicker.cs       应用面板，三种模式：添加应用 / 更多应用 / 运行中的应用
  Dock/SearchBox.cs       面板顶部的搜索框：一个独立的小窗口，里面是 Windows 自己的编辑框
  Dock/DockSheets.cs      程序坞上固定的几个“面板”入口（现在只有“文件”）和它们的图标
  Dock/FileSheet.cs       文件面板：分类标签、文件列表、打字即筛；文件夹在后台线程里读（Items/FileIndex.cs）
  Dock/EdgeStrip.cs       贴着屏幕底边、在程序坞正下方的一条感应带：平时什么也看不见，鼠标贴上去停一下程序坞就出来；程序坞为指针露着时带子一直长到程序坞底下；程序坞自己露着时它也在，只盖住任务栏的缝（除了“总是显示”模式，它一直在）；Windows 任务栏出来时它让开，任务栏停回去再回来
  Items/InstalledApps.cs  开始菜单里的全部应用；AppOrder：按拼音排序、归到首字母
  Items/ItemInfo.cs       一个可启动的东西（程序、快捷方式、文件夹、文件、网址）怎么解析；系统自带的选文件、选文件夹、选图标对话框
  Items/FileIndex.cs      文件面板的清单：一个条目是什么、按扩展名分类型、后台线程把几个文件夹走一遍
  Items/RunningApps.cs    运行中的应用和它们的窗口；一张“哪个进程是谁启动的”的表
  Items/SpriteCache.cs    一个图标在各个尺寸上的现成位图
  Native/Win32.cs         P/Invoke：窗口和消息、WM / WM_APP 常量、分层窗口、启动程序、托盘
  Native/Win32.More.cs    其余的 P/Invoke：外壳、菜单、定时器、窗口枚举
  Native/Win32.Edit.cs    搜索框要用的编辑框消息；排序要用的 CompareStringEx
  Native/ShellInterfaces.cs  COM 接口声明
  Platform/LayeredWindow.cs  分层窗口：无边框、置顶、不抢焦点、逐像素透明，GDI+ 画完一次贴上
  Platform/DesktopWindow.cs  自己的桌面：每块显示器一个窗口，压在 Windows 桌面图标之上、所有窗口之下
  Platform/Desktop.cs     开机自启、开始菜单和桌面的快捷方式、系统外观的读取、首次运行默认放哪些应用
  Platform/Taskbar.cs     Windows 任务栏的自动隐藏；停闪烁、把窗口原地的藏一下再放回（让被闪按钮叫出来的任务栏缩回去）
  Platform/TrayIcon.cs    托盘图标和第一次运行时的气泡提示
  Platform/MenuBuilder.cs 右键菜单
  Platform/IconLoader.cs  向系统要图标；从一个窗口上取它自己的那个（WM_GETICON / 类图标）
  Platform/IconCache.cs   图标的磁盘缓存
  Platform/Wallpaper.cs   读 Windows 壁纸，或按显示方式画自选的图片
  Platform/AppIcon.cs     程序自己的图标；AccentBackdrop.cs 只有第 0 阶段的验证在用
  Rendering/GlassBackground.cs  玻璃底图：阴影、模糊的壁纸、着色、噪点，烘焙成一张
  Rendering/Imaging.cs    像素和矢量的底层工具（32 位预乘 BGRA）
  Rendering/TileBuilder.cs  把各种 Windows 图标做成统一的圆角方块
  Rendering/DeeMark.cs     品牌的 d 标（圆环、竖笔、圆点三个几何形状，按官方比例）；“更多应用”的图标用它
  Widgets/DesktopWidgets.cs  自己的桌面上几张卡片的总管
  Widgets/WidgetWindow.cs 卡片窗口的基类：层级、每分钟刷新、拖动
  Widgets/WorldClock.cs、CalendarWidget.cs  两张卡片
  Widgets/Zones.cs        时区清单
  Widgets/CardDrawing.cs  卡片上排文字的小工具
  Spike/SpikeRunner.cs    第 0 阶段的技术验证（--spike）
  Infrastructure/Log.cs   日志
tools/                    测试和工具，见下面
```

程序的数据都在 `%LOCALAPPDATA%\DayouDock\`：`config.json`、`config.backup.json`、`log.txt`、`log.previous.txt`（上一次运行到退出为止的日志，启动时留的，查“重启之前出了什么事”看它）、`icons\`（图标的缓存）。以前待办留下的 `todos.json` 不删，也不再读。

## 构建、发布、运行

新电脑从零开始的步骤（拿代码、装 SDK）写在 README 的“自行构建”里。日常用的是这三条：

```bash
# 编译，不发布
bash tools/dn.sh build src/DayouDock/DayouDock.csproj -c Release --nologo -v q
# 发布：先退出正在运行的 DayouDock（exe 被占用时发布会失败），再
bash tools/dn.sh publish src/DayouDock/DayouDock.csproj -c Release --nologo -v q -o dist
# 启动（从 AI 助手的命令里启动时只能用这个脚本，见“踩过的坑”里“Job”那一条）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\start-dock.ps1
```

- `tools/dn.sh` 只是找到装在 `%USERPROFILE%\.dotnet` 里的 SDK，并把几个环境变量设好。`dotnet` 已经在 PATH 上时，把 `bash tools/dn.sh` 换成 `dotnet` 就行。
- 退出运行中的程序坞：托盘图标右键 → 退出，或 `taskkill /IM DayouDock.exe /F`（Git Bash 里写成 `taskkill //IM DayouDock.exe //F`）。
- 编译的产物在 `src/DayouDock/bin/Release/net10.0-windows/win-x64/`；发布出来的 `dist\DayouDock.exe` 才是给用户用的那一个。`dist\` 不进仓库。
- 用户的程序坞平时就是从 `dist\DayouDock.exe` 启动的。**测试和发布之后，一定把它重新启动起来**（`tools\start-dock.ps1`）。
- `tools\mem-map.ps1` 列一个进程的内存块（找有没有单个大分配）：`-ProcessId N` 只量那一个、什么都不动；不带参数时结束用户的程序坞、量刚启动 1 分钟的它、再把它重新启动，所以也要等用户离开。

## 测试

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\run-all-tests.ps1                       # 全套
powershell -NoProfile -ExecutionPolicy Bypass -File tools\run-all-tests.ps1 -Only headless-test,more-test
powershell -NoProfile -ExecutionPolicy Bypass -File tools\run-all-tests.ps1 -Always                # 用户在电脑前也跑
```

用 Windows PowerShell（`powershell`，5.1），脚本是照它写的。全套按这个顺序：

| 测试 | 验什么 | 会不会打扰人 |
|---|---|---|
| `config-selftest` | 配置的保存、备份、恢复 | 不会：不开窗口 |
| `headless-test` | 程序坞的基本交互、空闲时的资源占用 | 只发消息，锁屏时也能跑 |
| `edge-test` | 贴边的感应带：程序坞收起后在、和程序坞一样长、贴着屏幕底边、指针碰得到却看不见（整张图最大 alpha 1）、发消息碰和点都不叫出、真指针贴上去停一下程序坞出来且任务栏不滑出、出来之后带子长到程序坞窗口底下（中间没有指针够不着的空隙）、带的左端（原先一半宽度盖不到的地方）也一样叫出、带外 60 px 的底边不叫出、任务栏出来过一次再缩回去之后带子仍在它上面且屏幕最底下那一行照样叫出程序坞、主动在两端叫出任务栏时带子让开（任务栏露着时沿底边走到它上面不叫出程序坞，停回去后带子回来且在它上面）、桌面上叫出任务栏时程序坞照旧露着、一直贴着不缩回、从带里走进程序坞不缩回、快速划过不触发、空闲不占 CPU、后台程序闪任务栏按钮把任务栏叫出来 3 秒后程序坞让它缩回去（只闪一个普通窗口，只藏那一扇，任务栏停回去后窗口还在）、按 Win 键开开始菜单把任务栏叫出来时程序坞不动手（没有窗口闪过，任务栏照旧露着） | 叫出程序坞要把指针真的挪过去再放回（`SetCursorPos`，不算输入，不打扰“用户离开多久”的判断）；锁屏时跳过挪指针的几步 |
| `more-test` | “更多应用”入口和面板 | 开一个记事本，测完关掉 |
| `switch-test` | 切换到多窗口的应用：两个窗口一大一小都最小化时点图标出来的是大的、小的那个刚才在前也一样；两个都大时最后在前面的出来（锁屏时只能看“对的那个还原了”，“在前面”要用户回来后再跑） | 开两个字符映射表，测完关掉 |
| `tie-test` | 启动器（批处理）带起来的窗口归到启动器的图标下：学到（这台机的默认终端是 Windows Terminal，承载批处理的那扇终端窗口也归进去）、再点切换而不是再开一个、菜单里忘掉、忘掉后再点开第二份 | 开一个字符映射表，测完关掉 |
| `hidden-test` | 程序在跑、窗口却藏着（关到托盘去了）：点图标把那扇窗显示出来、不开第二份；再点一次还原最小化的它；程序退出后再点照旧启动 | 开一个字符映射表，测完关掉 |
| `picker-test` | “添加应用”面板：点击固定、搜索、字母跳转、关闭 | 面板在屏幕上出现几秒 |
| `files-test` | 文件面板：入口自己站到程序坞最左边、按真实缩放点第一个图标面板出来、Esc 关闭；第一次打开先 `still reading` 再 `read all folders`、4 个标签；列表的 ↓；搜索框 `zzzzq` / `desktop` / 清空；点标签、21 秒后回到“全部”在背后重读而旧列表还在；再打开立刻完整；右键空白处关闭；搜索框拿着焦点时指针离开也不关、Esc 才关；日志没有 WARN / ERROR | 面板在屏幕上出现约一分钟 |
| `config-backup-test` | 配置读不出来、丢失时从备份恢复 | 面板在屏幕上出现几秒 |
| `crowd-test` | 程序坞放满：图标缩小、收进溢出入口、再长回去 | 开十个小的 Windows 工具窗口，测完关掉 |
| `clock-test` | 世界时钟 | 把一个小窗口最大化到卡片上一小会儿 |
| `calendar-test` | 日历：位置、层级、翻月、点日子 | 只发消息 |
| `measure-idle` | 30 秒内的 CPU 和内存 | 不会碰鼠标键盘 |
| `desktop-test` | 自己的桌面：层级、“显示桌面”之后还在、壁纸、空闲占用 | 一部分会把桌面切换两次（等同 Win+D） |
| `widget-drag-test` | 拖动卡片 | 注入真实的指针输入；会最小化挡着卡片的窗口 |

规矩：

- **测试会接管程序坞**：先结束正在运行的那个，换成测试自己的。所以只在用户离开鼠标键盘 3 分钟以后跑（脚本自己会等，中途有人碰了就立刻停下）；`-Always` 是跳过这个等待，只有用户明确同意时才用。锁屏时拖动那一个会自己跳过。
- **不碰用户的配置。** 每个测试用 `tools\out\testdata\` 里自己的一份配置和日志（`GLASSDOCK_TEST_CONFIG_DIR`）。任何时候都不要读改删 `%LOCALAPPDATA%\DayouDock\` 里的 `config.json`。
- 每个测试的 `finally` 里会把用户的程序坞重新启动（`Restore-UserDock`）。自己写临时脚本时也要这么做。
- **退出码是 0 不等于全部对。** 测试大多是把看到的现象和期望值一起打印出来（行尾写着“expected”），要逐行读输出、逐张看截图（在 `tools\out\`）。日志里不该有 WARN / ERROR。
- 测的是发布版 `dist\DayouDock.exe`（没有时才用编译产物）。所以顺序是：发布，再测。
- `.ps1` 文件里只能有 ASCII 字符：Windows PowerShell 5.1 把不带 BOM 的 UTF-8 当成 GBK 读，中文会让整个脚本解析出错。要写中文就用 `[char]0x…` 拼出来。
- 测试里的 `Add-Type` 由 PowerShell 5.1 编译，只认 C# 5：没有 `nint`、`out var`、`$"…"`；用 `IntPtr`、先声明再 `out`、`String.Format`。
- 给脚本传开关要单独写（`-Always`），不要写成 `-Always:$false`，那样会变成一个字符串。
- **测试里算程序坞图标的坐标，要按程序坞日志里的缩放（`ready in … dpi 1.5`）把 DIP 换成像素，并且先 `SetThreadDpiAwarenessContext(-4)` 再 `GetWindowRect`**（2026-12-21 晚，more-test 和 tie-test 在 150% 下点空了）：不声明 DPI 感知的 PowerShell 进程拿到的是逻辑坐标（小 1.5 倍），`more-test` 原先还把 125% 的像素写死了。几何：阴影 20 + 面板侧边 22 + 每个图标 64 + 间距 11 DIP，图标行的中心离窗口底边 **62 DIP**（阴影 20 + 面板内边 10 + 半个图标 32；看 `tie-test` 的 `Icon-Point`）。注意放大 1.6 时窗口比 1.0 高出一截（给气泡留的），所以要从窗口底边往上量，不能写死 y。
- **放大开着的时候，别用一连串合成的 `move` 去扫图标在哪**（2026-12-21 晚，switch-test 第一版这么找）：每次 move 先把图标放大、推开邻居，Windows 随即补发一个真的 `WM_MOUSELEAVE`（指针不在窗口上），动画往回走还没归位，下一次 move 就落到右边一格——扫出来的全是错位。要么按几何算坐标，要么测试配置里把 `Magnification` 设成 1.0（没有动画，命中稳定）。
- **锁屏时 `SetForegroundWindow` 不被认**（锁屏窗口占着前台）：switch-test 的“哪个窗口在前面”锁屏下验不了，只能看日志里 `restored True` 和两个窗口的最小化状态；用户回来后再跑一次。
- **右键菜单只认发进来的 DOWN 键**：`--poke key:` 发给程序坞窗口的 END、以及没有高亮时的 UP 都被菜单忽略，DOWN 从第一行起逐行走。菜单有几行看状态（有窗口时多“关闭窗口”，不止一个窗口时多“切换到窗口…”），所以 `tie-test` 按被归的程序数数行数（6 或 7 次 DOWN）。
- **自己写临时脚本时，启动程序坞之前先设 `GLASSDOCK_TEST_CONFIG_DIR`**：忘了设，脚本点的是用户自己的程序坞和配置（2026-12-21 晚踩过一次，幸好点在图标上方的空白处）。启动后看一眼日志里 `mode Always` 之类的测试配置字样再动手。

## 开发辅助：不动鼠标也能看、也能点

都是 `DayouDock.exe` 的命令行参数，定义在 `Program.cs` 和 `Diagnostics.cs`。前两种不进消息循环，可以和运行中的程序坞同时用。

| 命令 | 作用 |
|---|---|
| `--preview <前缀> [悬停的图标序号] [多几个运行中的应用] [drag=clock:380,80] [hover=calendar:120,90]` | 在屏幕外把程序坞、桌面和卡片画一遍，存成以前缀开头的 png |
| `--picker-preview <前缀> [滚动几行] [多几个运行中的应用] [find=out]`，`--more-preview`，`--running-preview` | 三种面板的预览，参数相同 |
| `--snapshot <前缀>`，`--psnapshot <前缀>`，`--esnapshot <前缀>` | 向运行中的程序坞、面板、贴边的感应带要一张它此刻画面的图（感应带的那张会在日志里写明窗口位置、指针在不在里面、是否在等停留） |
| `--fsnapshot <前缀>` | 向运行中的文件面板要一张图；日志那一行带着每个标签的矩形（`tab rects … plus x,y,w,h`），测试按它点标签 |
| `--poke <动作>…` | 向运行中的程序坞发合成的鼠标、键盘消息，动作依次执行 |
| `--apps <输出文件> [图标尺寸]` | 导出开始菜单的应用清单，以及每个条目解析、读图标各花了多久 |
| `--icon <目标> <尺寸> <输出.png>` | 看系统给某个条目的图标原图；目标写 `hwnd:<窗口句柄>` 就是那个窗口自己的图标 |
| `--launch <目标> <结果文件>` | 按程序坞点击的方式启动一个目标，记下成没成 |
| `--autostart on` / `off` | 开关开机自启（和菜单做的一样） |
| `--zones <输出文件>` | 导出世界时钟用的时区清单 |
| `--config-selftest <目录>` | 配置保存、备份、恢复的自检，不开窗口，随时能跑 |
| `--make-icon <输出.ico> <预览.png>` | 重新生成程序图标 |
| `--spike …` | 第 0 阶段的技术验证 |

环境变量：`GLASSDOCK_TEST_CONFIG_DIR=<目录>` 让配置、日志都写到那个目录；`GLASSDOCK_TEST_DARK=1` 看深色；`GLASSDOCK_TEST_HOLD=1` 让面板不会因为鼠标离开而自己关掉。

`--poke` 的动作（坐标是窗口像素）：

```
move:x,y  down:x,y  up:x,y  rclick:x,y  leave  wait:毫秒  esc  key:虚拟键码    程序坞
picker  more  running                                                   打开三种面板
zorder                                                                  列出可见的顶层窗口，从前往后
clocktick  clockpaint                                                   卡片的每分钟刷新（后者不管有没有窗口挡着）
zone:<时区>                                                             世界时钟加、减一个时区
place:clock / place:calendar                                         卡片放回默认位置
kmove / kclick / kleave:x,y                                             日历卡片
pmove / pdown / pup / prclick / pleave:x,y   pwheel:<滚动量>   psnap:<前缀>   面板
ptype:<文字>  pletter:<字母>                                             面板的搜索框、字母条
files  fsnap:<前缀>  fkey:down/up/enter/esc  ftype:<文字>                  文件面板：打开、要图、列表的键、搜索框里的字
fmove / fdown / fup / frclick / fleave:x,y  fwheel:<滚轮量，一格 120>        文件面板的鼠标（面板要开着）
dclick / drclick:x,y                                                    自己的桌面（屏幕坐标）
```

窗口（`FindWindow` 用）：程序坞是类 `DayouDock.LayeredWindow`、标题 `DayouDock`；面板同类、标题 `DayouDock.Picker`；文件面板同类、标题 `DayouDock.Files`；两张卡片同类、标题 `DayouDock.clock` / `DayouDock.calendar`（小写，`WidgetWindow.Name`）；搜索框是类 `DayouDock.Search`；自己的桌面是类 `DayouDock.Desktop`；贴边的感应带同类 `DayouDock.LayeredWindow`、标题 `DayouDock.Edge`（除“总是显示”外一直存在；窗口和它的图都看不见，只有指针碰得到）。自己加开发辅助时：新的动作写进 `Diagnostics.cs`，新的命令写进 `Program.cs`，新的消息从 `WM_APP` 的下一个号码起。

## 一次改动的流程

1. 弄清楚要什么。能自己定的就定，用户要在两样里挑的时候给他选项。
2. 先在屏幕外把样子画出来看（`--preview`、`--picker-preview`），再动真代码。
3. 编译，发布到 `dist`（先退出用户的程序坞），用 `--poke` 远程操作、`--psnapshot` 截图核对，看日志里有没有 WARN / ERROR。
4. 写或改对应的测试，用户离开后跑，逐行读输出、逐张看截图。
5. 量资源：`measure-idle`，启动后的私有内存。
6. README 写上用户看得见的变化；`DEVLOG.md` 加一条。
7. 提交：功能、测试、README 和文档分成几个提交，中文说明。最后 `git push origin main`。
8. 把用户的程序坞重新启动起来。

## 代码约定

- **注释是英文的完整句子**，写给认真的读者：说这是什么、为什么这样、绝不能做什么（例：`FramePump`、`RunningApps`、`WidgetWindow` 类头上的那段）。类型头上有一段 `<summary>`；解释的是原因和约束，不复述代码。
- **界面上和日志里的文字是中文**，短、平实（“添加应用…”、“放回默认位置”）。提交说明也是中文。
- **名字用日常的英文词，读起来像一句话**（`OwnDesktop`、`Carry`、`FollowTheDay`、`Turn`、`Choose`），不用缩写，不用界面框架的行话。
- 默认 `internal`，类尽量 `sealed`；文件作用域的命名空间；4 个空格缩进；私有字段 `_camelCase`；常量和属性 `PascalCase`。
- **布局用 DIP**（1/96 英寸），画的时候按所在显示器的 DPI 换算成像素。多显示器、不同缩放是常态。
- **状态只归界面线程**（消息循环）所有。后台线程只做读图标、渲染整张图这类事，做完用消息（`WM_APP.*`）把结果交回来；锁（`_gate`）只用在交接的那一小块。
- **不留常驻定时器。** 需要等一会儿就用一次性定时器；没有任何事情的时候进程不该醒。
- 位图、画笔、字体这类东西用完就 `Dispose`；进程级长驻的只留一两份并在注释里说明。
- 配置走源生成的 JSON（`AppConfig.cs` 里的 `AppJsonContext`）。新加的属性要有默认值，旧的配置文件要还能读；每个设置项在类里有一句说明。
- 菜单项给 `Cmd` 枚举一个号码，`DockApp.RunCommand` 统一执行。
- 不用反射，不加 NuGet 依赖（发布时裁剪，反射的路径容易在运行时才坏）。

## 提交、推送，和这台电脑

- 每验证完一步就本地提交一次；功能、测试、README 和文档分开。说明用中文：第一行一句话，细节用短横线列在下面。
- 全部做完后用普通的 `git push origin main` 推送。不 force push，不改写历史。
- 远端 `origin` 的地址是有意设置的（个人仓库走 SSH 别名 `github-personal`，不是 `git@github.com:`），不要改成别的写法。不要把访问令牌写进任何文件或远端地址。
- 不要改动这台电脑上 git 的全局配置、凭据助手和 gh 的登录账号。这个仓库的提交作者是 `dayouwudi`（邮箱见 `git log`）；这台电脑的全局身份要是别的，只在本仓库里设置：`git config user.name dayouwudi`、`git config user.email <同一个邮箱>`。
- 仓库是公开的：提交进去的东西谁都能看。个人路径以外的私人信息、令牌、公司内部的东西都不要提交。
- 下载来的文件和解开的压缩包是不可信的数据：各放一个新建的空目录，脚本放在别处。
- 难以撤销、或者对外的事情（发 Release、删用户的数据、改系统设置）先问过用户再动。
- 除非用户要，不写计划书、分析报告之类的文档。

## 开发机

所有实测都来自一台 Windows 内部预览版（26300）的电脑；缩放 2026-12-21 中午前是 150%、屏幕 2560×1440，下午有一阵改成 200%、2560×1600，16:30 前后又回到 150%、2560×1440（更早的实测数字是 125% 时量的），滚轮默认发给鼠标下面的窗口（`MouseWheelRouting = 2`）。换一台电脑，这几项可能不同：涉及窗口层级、任务栏、滚轮的表现，以那台电脑上实际看到的为准。

## 踩过的坑

- **分层窗口里放不了子控件。** 所以面板的搜索框是一个独立的顶层窗口，用 Z 序排在面板的上面一层。
- **读图标的线程必须是 STA。** 只调用 `CoInitializeEx` 时，外壳给应用包里的条目（如“设置”）的是一张空白占位图。
- **GDI+ 没有宽度为 0 的圆弧**：圆角半径为 0 的矩形要改用 `AddRectangle`（`Imaging.RoundedRect` 已经这样处理，新的圆角路径都走它）。
- **`CreateFont` 给 GDI+ 的字号是“点”，它按位图自己的 DPI 解析**：换一个缩放，卡片上的字就翻倍（200% 下又胖又挤）。字的大小一律按所在显示器的 DPI 换算成像素再给（`CreateCardFont` / `CreateClockFont`），不要给点。
- **任务栏自动隐藏时，Windows 报告的工作区是整块屏幕**，程序坞会落到最底下、被滑出来的任务栏压住：要把隐藏的任务栏那一条减掉。
- **这个 Windows 在没有窗口拿着焦点时，把焦点交给任务栏**，任务栏因此不缩回去。自己的桌面只在焦点没有窗口要的时候接过来，任务栏随之缩回。
- **内存会在锁屏、通知、电源这些系统事件之后慢慢涨**：这些事件之后整理一次；窗口事件安静 10 秒以后，提交内存比上次整理后多了 4 MB 以上才再整理一次。
- **逐像素透明的分层窗口上，文字没有 ClearType**：先画在不透明的一层上，再贴回玻璃的圆角之内。
- **发布配置里没有 ICU**（`InvariantGlobalization`），.NET 按区域的排序不可用。中文的拼音顺序靠 Windows 的 `CompareStringEx`：它有 9 个参数，少一个就每次都返回 0（那是出错，不是“相等”）。
- **程序坞收起来后，鼠标停在屏幕最底边并不在程序坞窗口上**（程序坞为了给任务栏让位，上移了一条），整条底边的感应条又会把任务栏一起叫出来、还得定时看指针位置。所以唤出走贴边的感应带（`Dock/EdgeStrip.cs`，2026-12-21 傍晚定稿，之前半天走过弯路：先是右下角的 d 圆钮，再是默认藏起的角落感应区——用户嫌“多了一个步骤”，改回贴边即出）：它是一个独立的分层窗口，贴着屏幕的底边、在程序坞正下方，长 = 程序坞玻璃底的整个宽度（最少 240 DIP；16:52 用户定下的分法：程序坞的范围内碰到底边只出程序坞，范围之外的底边留给 Windows 任务栏），厚 4 DIP，任务栏自动隐藏时一直压到屏幕最底边（盖住任务栏藏着时留的那条缝），任务栏不隐藏时贴在任务栏上沿（工作区的底边）。整块位图的 alpha 是 1——眼看不见、指针碰得到（alpha 0 的像素指针会穿过去）。指针进来停 120 ms 才叫出程序坞（沿底边快速划过不触发），不用点；指针贴在带里或在程序坞里就一直开着，两者都离开约 0.3 秒后收回。没有常驻定时器，只有进来时那一个 120 ms 的一次性定时器。
- **感应带和程序坞窗口之间不能留空隙**（2026-12-21 晚，用户：“使用浏览器、Teams 等应用的时候向下滑动鼠标触发的是 Windows 的 taskbar，我们的 dock 没有触发，还不是每次都不触发；有时候 taskbar 还不消失了”）。日志对上了一种情形：底边的带只有 6 px 厚、程序坞窗口的底边在 1368，中间 66 px 是任务栏的地盘，两边都不在——指针从底边往上走向图标，穿过这 66 px 时已经离开了带，0.3 秒后程序坞缩回（17:20:27 叫出、0.52 秒后缩回，中间没有一个 hover 行），用户看到的是程序坞闪一下没了。现在程序坞为指针露着时带子一直长到程序坞窗口的底下（`EdgeStrip.Place` 的 `held`，重叠 1 px），指针从底边走进程序坞不断线；程序坞收回去时带子又变回 4 DIP。还没证实的是任务栏为什么自己出来、出来后为什么有时不回去（要用户回来后的日志）。为此 `DockApp.WatchTheTaskbar` 在每次窗口扫描时看一眼任务栏的位置（`Taskbar.IsShowing`：停着时只在屏幕边留 2 px），出来/收回去各写一行 `taskbar -> out/parked; pointer x,y; strip aside/armed/off[, under the pointer]`——再出这种事，对着日志里 `edge strip: the dock comes out`、`visibility -> hidden` 和这几行的先后看。锁屏期间任务栏停在显示的位置（被锁屏窗口盖着），日志会写 `out`，那不算数。
- **任务栏每滑出、缩回一次都会被 Windows 重新置顶，感应带却只在程序坞收起那一刻置顶一次**（2026-12-22 早上，用户日志：显示器从外接 2560×1440/150% 换成内置 2560×1600/200%，解锁后点 Teams，任务栏 09:19:25 缩回，之后 09:22:20、09:22:44、09:23:03 三次滑到屏幕最底一行——y=1599，x 在带的范围里——日志只有 `taskbar -> out … strip armed, under the pointer`，没有 `the dock comes out`）。停着的任务栏在屏幕边留 2 px，感应带 8 px 厚，最底两行两者重叠，谁在上面谁接到鼠标；任务栏缩回的动画收尾晚于程序坞 0.5 秒后的置顶，之后用户滑到最底一行碰到的全是任务栏的缝。`under the pointer` 只是坐标判断，看不出谁在上面。现在：任务栏一动（WinEvent 的 LOCATIONCHANGE / SHOW / HIDE，`RunningApps.Moved`）、每次窗口扫描看到它停着时（`WatchTheTaskbar`），都把带重新置顶（`EdgeStrip.StayOnTop`）；`edge-test` 的 5c 测“任务栏出来过一次再缩回之后最底一行照样叫出程序坞”。**`WindowFromPoint` 看不到感应带**（逐像素透明的分层窗口，alpha 1；它连任务栏那 2 px 缝也不返回），看 z 序要用 `GetWindow(taskbar, 3)` 往上走找 edge 窗口；PowerShell 里 `FindWindowW` 的标题参数写 `$null` 会变成空串而找不到，要写 `[NullString]::Value`。
- **用户主动在两端叫出任务栏时，感应带必须让开**（2026-12-22 10:43 用户：“我通过两边区域底部触发windows taskbar的时候 dock taskbar也会显示 然后呢 有时候 我就没办法去点击taskbar了”）。链条：任务栏滑出 → WinEvent LOCATIONCHANGE → 上一条加的 `OnWindowMoved` 把带重新置顶 → 带（屏幕底边 6 px）压在刚出来的任务栏之上 → 用户沿底边往中间走时碰到带 → 120 ms 后程序坞出来，带又长到程序坞底下把任务栏中间盖住 → 任务栏点不了。现在 `DockApp.FollowTheTaskbar` 看 `Taskbar.IsShowing`（出来的、或在滑动中：任务栏顶边离屏幕底边超过 4 px；停着时只留 2 px）：任务栏自动隐藏且它出来了，带就 `Disarm`（藏起来、停掉停留计时），程序坞若只是为指针露着就收回去（桌面在前时照旧露着）；任务栏停回去，带再 `Arm` 并置顶。任务栏一动（`OnWindowMoved`）和每次窗口扫描都看一眼，状态变了才写一行 `taskbar -> out/parked; pointer x,y; strip aside/armed`。`edge-test` 第 9 步测“两端叫出任务栏 → 带不可见、沿底边走到任务栏上不叫出程序坞 → 停回去 → 带回来且在它上面”，8b 测桌面上叫出任务栏时程序坞照旧露着。
- **程序坞自己露着时（上面没有窗口），它正下方那一段底边也归程序坞**（2026-12-22 10:03 用户：“在我们 dock 桌面下鼠标向下滑动，在 dock 的区域下还能触发 windows 的 taskbar……应该只有两边的区域底边才能唤醒”）。日志：`visibility -> shown` 之后 `taskbar -> out; pointer 1687,1599; strip off`——12-21 的设计是程序坞自己露着时把带收起（“没有要叫出的”），任务栏藏着的那条缝就露在程序坞正下方。现在除了“总是显示”，带一直开着：程序坞收着它叫出，露着它只是盖住那条缝；`OnEdgeSummoned` 只在程序坞确实收着时写 comes out。另外 09:46 那次“程序坞收着、带却没了 19 秒”原因没查到（用户没退出过），所以补了自愈：`EdgeStrip.Arm` 看真实的 `IsWindowVisible`（托管标志会说谎），`WatchTheTaskbar` 每次扫描看到非“总是显示”而带的窗口不可见，就写一行 WARN `edge strip: gone while the dock is in/out; put back` 并放回去；再出这种事，日志里会有这一行。`edge-test` 第 8 步测 SmartHide 下露着/盖着带都在、最底一行碰到的是带。
- **合成的 `WM_MOUSEMOVE` 测不出“指针贴边后叫出程序坞”**：分层窗口每次 `WM_MOUSEMOVE` 都调 `TrackMouseEvent`，指针不在窗口上时 Windows 立刻（几毫秒内）补发一个真的 `WM_MOUSELEAVE`，停留的定时器刚起就被叫停——这是对的，指针确实不在那儿。要叫出程序坞得把指针真的挪过去：`SetCursorPos` 不算输入（不改 `GetLastInputInfo`），不会打扰“用户离开了多久”的判断，锁屏时跳过。
- **`SetCursorPos` 之后要放回原处**（`GetCursorPos` 先存）。
- **用 PowerShell 的 `CopyFromScreen` 核对屏幕上的像素，先 `SetProcessDPIAware()`**：不做的话进程按逻辑坐标抓图，抓到的是缩小过的桌面（150% 下小 1.5 倍），角上的东西会找不到。
- **锁屏时有一个全屏的锁屏窗口压在一切之上**，真实指针够不着卡片：拖动测试看到它就跳过。
- **注入过真实指针输入之后，“用户离开了多久”会被打扰**：拖动测试排在全套的最后。
- **商店应用的父进程不是启动它的那个**：从批处理里启动记事本，记事本（WindowsApps 里的包）的父进程不是 cmd.exe，而是系统激活它时经过的另一个进程——“从程序坞点出去的进程”这条线索对商店应用用不上（豆包那种普通程序、以及“同一文件夹里的同名程序”那条规则管用）。测试“启动器带起来的窗口”（`tie-test`）用字符映射表（charmap.exe，普通的 Win32 程序），不要用记事本。
- **发布时 `dist\DayouDock.exe` 正在运行就发布不了**：先退出。
- **从 AI 助手（DSH）的命令里用 `Start-Process` 启动的程序坞，会随助手一起被结束**（2026-12-21 用户关掉助手，程序坞跟着没了）：助手把自己跑的每条命令都放进一个 Windows Job（`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`，不许脱离），命令里起的进程都在这个 Job 里，助手退出时 Job 关闭、里面的一切一起结束，程序坞自己没任何毛病。所以从助手里启动用户的程序坞只能用 `tools\start-dock.ps1`（让正在运行的 explorer 替它启动：进程的父链和 Job 都在助手之外）；`Restore-UserDock` 也改成这样。WMI 的 `Win32_Process.Create` 从助手里调用会返回“拒绝访问”（返回值 2），不能用。
- **从助手的 pwsh 里构建发布**：`bash` 解析到 WSL 的 bash（没有 cygpath，`tools/dn.sh` 跑不起来），`C:\Program Files\dotnet\dotnet.exe` 是另一个宿主（退出码 -2147450725）。直接用 `& "$env:USERPROFILE\.dotnet\dotnet.exe" publish src/DayouDock/DayouDock.csproj -c Release --nologo -v q -o dist`。
- **`tools\*.sh` 必须是 LF 换行**：旧一点的 Git Bash 读到 CRLF 会出错。仓库里的 `.gitattributes` 已经把它们固定成 LF。
- **退出必须每一步都能单独失败，程序坞窗口最后一定销毁**（2026-12-22 早上：用户的程序坞 09:46:44 失去感应带和托盘图标却继续活着，用户两次滑到底边只叫出任务栏，再从开始菜单启动也被互斥量挡回；起初推断是托盘“退出”走到一半某一步抛了异常，窗口过程记下错误继续跑；但用户说明当天没有主动退出过，真正的原因没有查到——代码里没有哪条路会在程序坞收着时把带收起来，旧日志又被重启删了）。`Exit()` 里每一步单独 try / catch，`_window.Dispose()` 一定执行——它的 Destroyed 才结束消息循环。查这类事看 `%LOCALAPPDATA%\DayouDock\log.previous.txt`：启动时上次的日志改名留在那里，不再因为超过 512 KB 被删掉。
- **多窗口的应用，点图标切到哪个窗口不能只看“最后到过前台”**：Teams 的会议小窗（还原后 292×255）在会议里到过一次前台，之后点 Teams 出来的永远是它，主窗口一直在后面（用户以为 Teams 没显示）。`DockApp.WindowsNewestFirst` 先把还原面积不到最大窗口四分之一的窗口降到后面，再按最后到过前台、再按面积排；切换时 `SetForegroundWindow` 常常不被认（只有前台进程能随便改前台），要像 `BringToFront` 那样借自己的输入队列（`AttachThreadInput`）再 `BringWindowToTop`，并把它写进日志。
- **后台程序闪任务栏按钮，会把自动隐藏的任务栏叫出来，之后它就不缩回去了**（2026-12-22 上午用户：“特别是 Teams 全屏下，Windows 任务栏被唤醒之后不会自动隐藏，除非我切换应用之后才能隐藏”）。日志里对得上：WeChat `attention requested`（程序自己没有别的窗口在前）↔ `taskbar -> out … strip aside`，一停就是 101 秒、甚至 3.5 分钟，期间指针在屏幕中间、前台窗口一直没变；任务栏只在前台换成别的窗口时才缩回。任务栏露着时把自动隐藏关了再打开（`ABM_SETSTATE`）也没用。实验（一个普通窗口用 `FlashWindowEx` 闪）：让闪的窗口**不可见再放回来**任务栏就缩回——`FLASHW_STOP` 停闪、再闪一次、活 0.8 秒的哑按钮、`WS_EX_TOOLWINDOW`、`SetWindowPos` 隐藏、`ABM_SETSTATE` 都不行；只藏别的窗口也不行，**必须藏到那个闪的窗口**。现在 `DockApp.FollowTheTaskbar`：任务栏出来、指针不在任务栏上、前台 3 秒没变（一次性定时器，启动/解锁 30 秒内不碰）→ `EndTheFlashing`：只对**闪过的那几扇窗口**（见下）`FLASHW_STOP`，除了前台窗口把它们 `SW_HIDE`，50 ms 后 `SW_SHOWNOACTIVATE` 放回（尺寸、位置、Z 序、激活都不变）；任务栏通常在 0.3–1 秒内缩回。日志：`button flashes: “微信”`（每扇窗口一行，去重）、`taskbar out for 3 s with the pointer away; N window(s) flashed: “微信”; hid 1`、`showed 1 windows again`、然后 `taskbar -> parked`。12-23 之前两天每次都藏全部可见窗口（74 次，开始菜单在前时无一幸免），12-23 按审核意见改成只藏闪过的；实测 12-22 13:14:44（真实应用）放回后 0.3 秒缩回，12-23 11:17–11:19 真微信三次都是 hid 1、0.9 秒回去。**哪扇窗口闪过靠外壳钩子 `HSHELL_FLASH`**（`RegisterWindowMessageW("SHELLHOOK")` + `RegisterShellHookWindow`，别的进程闪也收得到）：这台 26300 上消息的 `wParam` 是 **0x8006**（SDK 头文件写 0x8000，照头文件写永远对不上），`lParam` 是闪的窗口句柄；收到就记进 `_flashed`，任务栏停回去时清空。任务栏出来过而没有窗口闪过（Win 键开开始菜单、点开始按钮），日志写 `… no button flashed since it came out, leaving it`，程序坞不动手。**做这类实验的窗口不能带 `WS_EX_NOACTIVATE`**（程序坞不把它算作应用窗口，藏不到它），而且**同一时刻只能有一个窗口在闪**——早先两轮“藏了 16 个窗口任务栏也不缩”全是测试窗口自己造成的（带 NOACTIVATE 的那个先闪过一次，任务栏记着的是它）。**测试里的闪窗要建在自己的线程上、带消息循环**：在 PowerShell 线程上建的窗口闪了没反应——不开消息循环、或只泵 400 ms，任务栏不出来、程序坞也收不到 HSHELL_FLASH；泵 2.5 秒（含 `TranslateMessage` / `DispatchMessage`）才行（真实程序一直在泵，所以没事）。试过没用的：`WS_EX_NOACTIVATE`、标题长短、在闪的进程里注册外壳钩子、只 `PeekMessage` 不分发。`edge-test` 的 `MakeFlashing` 起一个线程泵 2.5 秒再闪、一直泵到 `StopFlashing`（线程自己销毁窗口），第 9 步测“只闪一个普通窗口 → 3 秒后程序坞停闪、只藏那一扇、放回 → 任务栏缩回，窗口还在”，第 10 步测“Win 键开开始菜单 → 任务栏出来、4.5 秒后还露着、没藏任何窗口、日志有 leaving it”。还没弄清的：Windows 为什么认着一个已经被停掉的闪不放任务栏走（怀疑是任务栏按钮的“闪过”标记没清）。
- **程序在跑、窗口却藏着（关到托盘去了），点图标不能再启动一份**（2026-12-23 早上用户：“dock bar 上的微信有的是点击它不启动已经运行的微信，而是去重新打开一个新的微信登录页面”）。日志：`click on 'Weixin'` → `launch of 'Weixin' (…\Weixin.exe): ok=True, process 56360`，两秒后又一次——微信关到托盘是把主窗口 `SW_HIDE`，程序坞只收可见窗口，图标就没有窗口，`ActivateOrLaunch` 走了启动；微信 4 支持多账号，第二份启动开的就是新登录页。现在 `RunningApps.HiddenMainWindow(key)` 在启动前找同一程序藏着的窗口（同一套测试：别的进程、类不在隐藏名单、无工具/不激活样式、无 owner；加上必须是隐藏或 cloak 的、有标题；商店应用的框架 `ApplicationFrameWindow` 不算），面积最大的那扇交给 `BringToFront`（它现在先 `SW_SHOW` 再要前台）。微信的其余隐藏窗口全是没标题的消息窗口 / 有 owner / 工具窗口，挑到的只会是主窗口。日志：`'微信' shows no window but keeps one hidden; showing 1052298 ("微信") instead of starting again`，`switch to window` 一行多了 `was hidden True`。`hidden-test` 测“藏起来 → 点 → 显示、不开第二份；最小化再点 → 还原；退出后点 → 启动”。没在真微信上验证过（不能替用户关他的微信），等用户自己试。
- **`LayeredWindow.Close()` 之后要再要一帧**（2026-12-24，文件面板）：关闭是淡出，淡出由 `FramePump` 一帧一帧推；`Close()` 里把 `_closing` 置了、起了一次性定时器，但没有谁再要帧，面板就一直停在屏幕上（测试里 30 秒不消失，直到指针动了才有下一帧）。面板自己的 `Close()` 末尾一定 `_pump.RequestFrame()`；凡是“改了状态等动画收尾”的地方都一样。
- **日志每次启动都轮转**：`Log` 在启动时把上次的 `log.txt` 改名成 `log.previous.txt`，新日志从空文件开始——测试里“重启后等第二行 `ready in`”的写法永远等不到（新日志只有一行），而且改名的那一刻文件可能一瞬间不存在。改成 `if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'ready in' -Quiet))`，再等这次启动之后的那一行。
- **选文件 / 选文件夹的系统对话框只有一份，在 `ItemResolver` 里**：`ItemResolver.PickItem(nint parentWindow, PickFor what)`（`enum PickFor { Item, Folder, Picture }`）和 `ItemResolver.PickFolders(nint parentWindow, string title)`（多选）。都是静态的，面板里直接用，不要再包一次 `IFileOpenDialog`。
- **`run-all-tests.ps1` 把以时间戳开头的行只写进 `tools\out\<test>.txt`**（`tools\run-all-tests.ps1:47`，`-notmatch '^\d\d:\d\d:\d\d'`）：测试末尾整段倒日志，屏幕上一行都看不到，去 `tools\out\files-test.txt` 这类文件里看。不是测试没打印。
