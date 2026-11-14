# 签到总控部署说明

统一入口（端口 3000）：

- `/control` 签到总控：进程预检、真实任务状态、实时日志、手动重启哔哩面板
- `/Tieba` 贴吧签到（面板原生页面，账号增删改查 + 检测 + 立即签到 + 上游同步）；`/tieba` 会 302 到这里
- `/` 哔哩哔哩面板（源码构建版 BiliBiliToolPro）

网关把 `/control` 与 `/api/*`（网关自有接口）之外的请求反向代理到本机 `127.0.0.1:8080` 的 BiliBiliToolPro，并在页面注入“签到总控 / 贴吧签到”入口。

贴吧签到是面板的原生模块（`Ray.BiliBiliTool.Agent/DomainService/Application/Web` 四层都有实现），由 Quartz 定时任务 `BiliJob.TiebaJob` 执行；网关只负责预检、触发与日志展示，不重复执行签到。全流程不依赖青龙面板。

## 面板会话代持

预览环境会拦 `/login`，网关把入口映射为 `/enter`。为了访问根路径直达面板首页：

- 网关用 `data/config.json` 里的 `adminUser` / `adminPassword` 服务端调用 `POST /auth/login`，拿到 `BiliToolWebAuth` Cookie 后由网关代持（内存缓存 15 分钟，过期自动重新登录）。
- 反代请求自动带上该 Cookie，浏览器侧不再保存面板登录 Cookie；上游返回的同名 `Set-Cookie` 会被剥离。
- 网关登录失败时降级到 `/enter` 登录页。

## 进程预检

任何签到任务启动前都会先执行预检（`runPreflight`）：

1. 读取实时进程表，识别网关与 `BiliBiliTool.Web.dll` 进程、僵死进程。
2. 用 8080 端口探测哔哩面板；无响应或进程缺失时杀掉旧进程并重新拉起。
3. 复查端口与进程，给出“可用 / 不可用”结论，并写入预检日志。

触发时机：

- 网关每次启动
- 每 5 分钟周期性检查
- 每次贴吧手动签到之前
- 总控页面“预检并汇报”

所有汇报均实时读取日志文件，不依赖内存状态。日志为空或读取失败会如实显示。

## 日志

| 文件 | 内容 |
| --- | --- |
| `data/preflight.log` | 每次预检的实时过程与结论 |
| `data/bilitool.log` | 哔哩面板 stdout/stderr（贴吧签到日志也在这里，总控页只取其中贴吧相关行） |
| `data/gateway.log` | 网关启动与签到触发记录 |

## 启动

```bash
cd /workspace/app
./start.sh
```

启动时网关会自动预检并拉起哔哩面板，无需手动启动两个服务。面板运行态为 `/workspace/bilitool/build/web`，由 `/workspace/dotnet-sdk/dotnet` 启动，并带 `TZ=Asia/Shanghai`（“今日任务”的跨日判定与调度时区都依赖它，缺了会按 UTC 跨日）。手动启动面板时也要自己设置该时区，或直接调用 `POST /api/control/restart-bili` 让网关托管重启。

## 哔哩哔哩

1. 打开根路径，网关会用代持会话直接进入面板首页；未配置管理员账号时落到 `/enter` 登录页。
2. 在本地 `data/config.json` 配置 `adminUser` / `adminPassword`，到 `/Admin` 可修改密码；配置文件包含凭据，应保持私密并排除版本控制。
3. 到 `/BiliAccount` 或 `/Schedules` 触发扫码登录。
4. 在 `/Schedules` 启用 `Daily`、`LiveLottery` 等任务并设置时间。

使用 `scripts/reset_admin_password.py` 或 `/Admin` 修改面板密码后，同步更新本地 `data/config.json` 的 `adminUser` / `adminPassword` 并重启网关，使会话代持使用新凭据。密码重置脚本只修改面板数据库，省略密码参数时会安全提示输入。

首次创建空数据库前，通过项目环境变量 `USER_WEB_INITIAL_ADMIN_PASSWORD` 配置初始管理员密码；已有数据库继续使用原账号和密码。

## 百度贴吧

1. 打开 `/Tieba`，点击“添加账号”，粘贴包含 `BDUSS` 的完整 Cookie（通常还需要 `STOKEN`）。
2. 点“检测”校验 Cookie 是否有效，然后“立即签到”或等待定时任务（默认 `TiebaTaskConfig:Cron` = `0 10 0 * * ?`，每天 00:10）。
3. 账号明文保存在面板数据库 `config/BiliBiliTool.db` 的 `bili_appsettings` 表，键为 `TiebaCookies:{index}`，与 B 站账号同一套存储机制。
4. “同步上游”按钮会拉取 `Sitoi/dailycheckin` 仓库 `main` 分支的 `dailycheckin/tieba/main.py`（MIT），记录 SHA256 与最新提交，并把副本落到 `config/tieba-upstream/main.py`。签到算法（签名、错误码、节奏）与该上游脚本对齐。

## 面板上游更新检查

面板 `/about` 页有“上游更新”卡片，点击“检查上游更新”会调用 `GET /api/panel/upstream`（需登录），比对本地构建提交与上游 `RayWangQvQ/BiliBiliToolPro` `main` 的最新提交、最新 Release。

- 上游信息通过 GitHub Atom feed 读取（`commits/main.atom`、`releases.atom`），避开 GitHub API 限流。
- 本地构建提交号来自程序集 `InformationalVersion`；发布时必须注入：
  ```bash
  dotnet publish src/Ray.BiliBiliTool.Web/Ray.BiliBiliTool.Web.csproj -c Release \
    -o /workspace/bilitool/build/web \
    /p:InformationalVersion="0.0.0-dev+<git-commit>" \
    /p:IncludeSourceRevisionInInformationalVersion=false
  ```
  第二个参数用于阻止 MSBuild 再次追加 SourceRevision（否则提交号会变成两段，误报“有更新”）。
- 未注入提交号时接口返回提示信息，不误报更新。

## 目录

```text
/workspace
├── app/                      # 网关、总控页、日志与数据
│   ├── public/control.html   # 签到总控页面
│   ├── scripts/              # 上游脚本参考副本与工具
│   └── data/                 # 网关配置与日志
├── bilitool/
│   ├── runtime/              # 官方 4.2.3 镜像提取的运行环境（备用）
│   └── build/web/            # 源码 publish 产物（当前运行态）
├── BiliBiliToolPro/          # 面板上游源码（RayWangQvQ/BiliBiliToolPro，贴吧原生模块在此）
├── dotnet-sdk/               # .NET SDK 10.0.402 / runtime 10.0.13
└── app/scripts/dailycheckin_tieba.py  # 贴吧上游参考（Sitoi/dailycheckin，MIT）
```

上游仓库：

- 面板：https://github.com/RayWangQvQ/BiliBiliToolPro
- 贴吧脚本算法与跟踪：https://github.com/Sitoi/dailycheckin
