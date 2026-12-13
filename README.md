# 启动台 · ServiceStartupCheck

启动台是一个运行在 Windows 本机的网页面板。登录后打开一个页面，就能看出哪些常用程序已经运行、哪些还没启动。可以逐个启停，也可以一键启动所有已停止的程序。

## 快速开始

1. 在 Windows 上安装 .NET 8 SDK，下载并解压源码。
2. 双击 `OpenPanel.cmd`。首次运行会构建应用、注册当前用户的登录启动项，并用默认浏览器打开 [本机面板](http://127.0.0.1:10694/)。
3. 点击列表右侧的铅笔图标，把 Magpie、Sniplite、Battery 和网站聚合的示例路径改为实际安装路径。未安装的条目可以移除。

登录后只有面板自动打开，列表中的程序由你手动启动。要取消登录启动，在 Windows 的「运行」窗口输入 `shell:startup`，删除 `ServiceStartupCheck.lnk`。

## 日常使用

面板每两秒刷新一次，也能识别从桌面启动的程序。点击服务名称可打开启动文件所在的文件夹。关闭多个实例前会请求确认，正常退出失败后可确认强制结束。

在服务列表里分别启动和关闭程序。用「添加服务」录入本机 `.exe` 或 `.lnk` 的完整路径。普通快捷方式继承其目标、启动参数和工作目录。经过脚本或启动器的快捷方式可另填实际运行的 `.exe` 作为监测路径。

点击 Magpie 的「启动」后，等状态变为「运行中」，再点「打开网页」。关闭应用时会先请求正常退出。Battery 的窗口关闭操作会隐藏到托盘，可从托盘菜单选择「退出」，或在面板提示后选择「强制结束」。

条目配置保存在 `data/services.json`。若固定端口 `10694` 被占用，可查看 `data/panel-startup.log`。配置与日志只保存在本机。

## 开发

后端使用 ASP.NET Core，前端使用原生 HTML、CSS 和 JavaScript。以下命令可手动构建并打开面板，适合只想试用、无需注册登录启动项的用户。

```powershell
dotnet build -c Release
.\bin\Release\net8.0-windows\ServiceStartupCheck.exe --open
```

后台和页面都绑定到本机回环地址。用 `--port=4387` 和 `--data=D:\path\to\test-data` 可以启动独立的验证实例。
