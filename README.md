# CC Switch Port Doctor

用于诊断和修复 CC Switch 与 Clash Verge / Mihomo 同时使用时可能出现的本地端口绑定问题，例如：

- 启动路由服务失败
- 启动代理服务器失败
- 地址绑定失败
- `os error 10013`

## 文件说明

- `tools/ccswitch-port-doctor.ps1`：命令行诊断与修复脚本。
- `tools/gui/CcSwitchPortDoctorGui.cs`：Windows Forms 图形界面源码。
- `tools/gui/build-gui.ps1`：GUI 构建脚本，会输出到 `dist/`。
- `fix-ccswitch-bind-error.cmd`：一键修复入口。
- `watch-ccswitch-bind-error.cmd`：监控日志并自动修复入口。

## 使用方式

双击 `fix-ccswitch-bind-error.cmd` 可执行一次检测和修复。

双击 `watch-ccswitch-bind-error.cmd` 可进入日志监控模式，发现绑定错误后自动尝试修复。

也可以直接运行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\ccswitch-port-doctor.ps1
```

构建 GUI：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\gui\build-gui.ps1
```

构建产物位于：

- `dist/ccswitch-port-doctor/CCSwitchPortDoctor.exe`
- `dist/CCSwitchPortDoctor-win-x64.zip`

## 分发

仓库不提交 `dist/`、`.exe`、`.zip` 等构建产物。发布给其他人使用时，应把 `dist/CCSwitchPortDoctor-win-x64.zip` 上传到 GitHub Releases。

如果使用 GitHub Actions，推送形如 `v0.1.0` 的标签后，会自动构建并创建 Release：

```powershell
git tag v0.1.0
git push origin v0.1.0
```

## 注意

修复操作可能会重启 WinNAT 服务，并按选项重启 CC Switch / Clash Verge。进行下载或代理传输时，连接可能短暂中断。
