CCSwitchPortDoctor

用途:
  修复 CC Switch 与 Clash Verge/Mihomo 同时使用时可能出现的端口绑定失败问题:
  - 启动路由服务失败
  - 启动代理服务器失败
  - 地址绑定失败
  - os error 10013

使用:
  1. 双击 CCSwitchPortDoctor.exe。
  2. 先点“检测”查看端口状态。
  3. 遇到报错时点“一键修复”；需要管理员权限时会自动弹 UAC。
  4. 也可以点“开始监控”，让工具监听 CC Switch / Clash Verge 日志并自动修复。

说明:
  默认检测 CC Switch 的 15721 端口，并从 Clash Verge 配置中读取 mixed-port 和 DNS listen 端口。
  默认修复动作会刷新 WinNAT，并按勾选项重启 CC Switch 和 Clash Verge。

安全提示:
  修复时会重启 WinNAT 服务，并可能按勾选项重启 CC Switch / Clash Verge。
  如果你正在用代理下载或传输数据，修复期间连接可能会短暂中断。
