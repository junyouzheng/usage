# usage

Windows 托盘程序，用来查看 SuperGrok 周额度（各产品共用同一周额度池）。

登录信息读取自本机 `~/.grok/auth.json`（先运行 `grok login`）。程序不会把令牌写回该文件。

## 功能

- 不占用任务栏，只显示系统托盘图标
- 窗口固定在工作区右下角，底边紧贴任务栏，宽 400，高度随内容升高，不能拖动、不能改大小
- 单击托盘图标：一次打开，再点一次隐藏。托盘没有右键菜单
- 窗口底部左侧是「刷新」和更新时间，右侧是「自启动」和「退出」。点「退出」后要再点红色「确认」才会结束程序；点「取消」或把窗口缩回托盘则不退出。打开「自启动」后，登录时只驻留托盘，不弹出窗口。手动打开程序仍会显示窗口。程序已经在运行时再打开，会把现有窗口显示出来
- 启动时先显示上次刷新的结果，并马上在后台再拉一次。成功后每 15 分钟再拉一次，从这次完成时重新计时。失败时按 1、2、5 分钟重试，之后仍是 15 分钟。当前周期结束时也会刷新。刷新失败时保留上一次成功的结果。刷新进行中「刷新」按钮不可点
- 托盘图标显示剩余百分比，浅色任务栏用深色数字。还没有成功刷新过时，图标显示「—」

命令行一次性查询：

```bat
usage.exe --once
usage.exe --silent
```

`--silent` 只创建托盘图标，不打开窗口。开机自启动注册的就是这条命令。

## 本地编译

仓库只保留源码。需要本机安装 .NET 8 SDK，自行编译后运行。

```bat
dotnet test tests/usage.Tests
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```
