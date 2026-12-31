# BiliTool + 贴吧

BiliTool 基于 [RayWangQvQ/BiliBiliToolPro](https://github.com/RayWangQvQ/BiliBiliToolPro) 的 [b7fa477](https://github.com/RayWangQvQ/BiliBiliToolPro/commit/b7fa477e547f82fd29ef5671da6ec74ffec3df65)，保留原有页面、账号管理、设置和调度，另有明确记录的大会员积分兼容补丁与默认关闭的可选增强，不宣称 Bili 源码完全未修改。侧栏单独增加「贴吧」入口，贴吧配置与 B 站账号分开存储。

所有编译、测试和打包在本仓库的 [GitHub Actions](https://github.com/wyyqdg/ok/actions/workflows/linux-web.yml) 执行。每次 master 的代码更新或手动运行成功后，自动发布到 [Releases](https://github.com/wyyqdg/ok/releases)。两个架构均通过启动验证后才发布，不需要在电脑或服务器上安装 SDK、Node 或执行编译。

贴吧请求恢复跟随接口返回的跳转，不再额外限制目标主机、端口或 HTTPS 降级，保留最多 3 次跳转以防循环。初始接口地址仍使用 HTTPS；若接口跳转到 HTTP，后续 Cookie 和登录参数可能明文传输，请了解这一风险。不同账号仍不会共享自动 Cookie 容器。手动签到与定时签到统一经过 Quartz，执行记录可在「计划与日志」查看。关注列表获取不完整或有账号未完成时会显示失败，不再把部分完成报告为全部成功。贴吧设置在点击保存前仅为草稿；本轮也将公共任务配置改为独立草稿，避免未保存的增强开关影响正在运行的任务。

## Bili 大会员积分兼容补丁

以下两处补丁针对已知接口兼容与完成确认问题。工作流继续逐段核验它们；本轮额外增强通过逐文件哈希清单审计，其余上游源码继续精确比较。

- `TaskInfo.cs`：上游已标为废弃的 `sing_task_item` 改为可空、非必填，允许任务总览不再返回旧签到元数据。签到仍走原有的新接口；任务状态、任务标识和积分数据等关键字段没有一并放宽。
- `VipBigPointDomainService.cs`：完成接口未成功，或者再次查询后的服务端状态不是已完成（`state=3` 且 `complete_times>=1`），均作为真实失败保留，让原有记录与补做机制处理；缺失有效任务总览也不会显示成功。原有已完成任务与失效任务的跳过方式不变。
- 不再把每个成功子项固定打印成「经验 +10」；日志只确认服务端任务状态，实际到账仍需以 B 站积分明细为准。签到增加 5 分或总余额增加，不能证明所有子项都已得分。
- 解析兼容修复不代表接口、网络、登录或账号风控问题一定消失，也不会把真实失败强行变成成功。发布包更新并重启后才生效；历史失败记录不会被回写为成功，下次执行或按原有方式补做后重新确认。

## 本版任务修复与升级提醒

仍以官方 Web 为主。参考分支 12 月 23 日更新的是青龙下载脚本和测试，并非更新的 Web 任务实现。官方已有的设备处理、投币查询降级、WBI 视频详情、天选筛选和稍后再看继续使用。见 [逐项比较与开关说明](docs/bili-enhancements.md#官方与参考分支如何取舍)。

- 每日任务可选随机分区榜、扩大投币候选、从最早投稿开始扫描；粉丝牌可选跳过 100 级及以上；充电可选按业务时区在月末执行。**五项默认关闭**，不需要青龙或额外服务。
- 专栏和视频共享一次投币预算；结果不明时停止本轮。批量取关先验证完整分组与成员列表。多账号执行保留部分失败，今日任务按实际目标核对投币，查询失败不自动补做；当天已有执行记录的充电与批量取关不参加自动、整卡或一键补做，核实后仍可单项补做。

- 任务取消不再被“失败后继续”的拦截器吞掉；每日任务状态未知时跳过观看分享，其他独立步骤仍继续，并保留整体失败结果。
- 普通视频观看、分享和会员福利的接口拒绝或空响应不再只写日志后当成功；分享使用对应视频页的 Referer，遇到 -403 仍只跳过、不反复重试。
- 设备 Cookie 按实际缺失字段补齐，完整设备身份保持稳定；文件保存按完整 UID 精确匹配，原子替换并保留其他账号和配置，避免并发刷新覆盖。
- 直播 Cookie 正确解析 Set-Cookie；心跳参数丢失时有界重建连接链，保留已确认时长，不把失败请求计入观看；天选挂件兼容不同位置与字符串标识。
- **B 币券充电默认关闭，必须明确填写接收 UP 的正整数 UID**，不再用空值或 -1 回退到预设对象，也不能给当前账号充电。充电使用全部可用券余额；留言失败不会把已成功的充电改记为失败。

升级不会擅自清除或改写已有数据库配置。若原来开着充电，请升级后先核对接收 UID；空值或 -1 会被阻止，需要填写目标或关闭任务。先停服、备份整个 config/，使用下方预编译包更新；无需本地或服务器编译。修复边界和未移植内容见 [详细说明](docs/bili-enhancements.md#任务修复与兼容适配)。

## Web 兼容修复

保留原有页面、侧栏和任务设置，增强开关放在对应任务的配置页中。页面标题随站内切换更新，登录页和正文声明中文；不再依赖 Google Fonts 才能完成首屏加载。登录表单在浏览器连接初始化完成后启用，避免慢速初始化期间输入被重新渲染覆盖，并提供浏览器自动填充标识。浏览器禁用本地存储时仍能登录、浏览和切换当前页面的主题，只是不保存主题偏好。

今日任务的单项补做异常会显示提示，不再中断整个页面；手动刷新优先于更早的后台响应。离开页面会取消状态查询，但不会仅因换页而取消已经开始的手动任务，执行记录仍按原流程保存。批量补做提示只报告处理数量，不将其表述为全部成功。窄屏任务操作区和长摘要可换行。计划历史清理改为按现有 EF 映射查询，修复 SQLite 列名及时间类型不匹配；保留原有保留期边界。

云端发布流程增加 Chromium / WebKit 浏览器检查，覆盖登录后返回原地址、站内标题更新、320/768/1280 像素布局、移动侧栏、账号弹窗、暗色偏好与存储禁用。使用隔离空数据库，不添加真实平台账号，也不执行签到、播放、投币或付款；WebKit 检查不等同于所有 iPhone 或 App 内置浏览器的实机认证。

## 默认关闭的可选增强

参考 [kizunerwe/BiliBiliToolPro@2f89308](https://github.com/kizunerwe/BiliBiliToolPro/commit/2f89308eced07b16d0739bf2dc6a2652d11dffa2)，按模块适配，而非替换整个上游：

- 账号管理新增按 UID 保存的 **TV 授权**；「会员大积分配置」可选择服务端倒计时与完成复查的剧集任务流程。
- 「今日任务 → 大会员积分」把「观看剧集」单列，按积分中心返回的当天进度显示。未完成可点「只补观看」，不会重新签到、领福利或浏览；未确认时先刷新。TV 和普通流程对应同一项任务，切换设置不重置进度。
- 「实际执行」显示面板提交且积分中心确认的方式和时间（例如「普通流程 · 08:20」或「TV 授权 · 10:35」），与「当前设置」分开。旧记录或在其他地方完成的任务显示「平台已完成，来源未知」。本版首次启动自动给执行记录表增加一个可空字段，请停服备份并保留整个 `config/` 目录，无需手动执行 SQL。
- 「计划任务」显示中文名、原始作业名、执行时间和对应设置。大会员积分的「执行整组」和「去今日任务单独补看」是两个不同入口，详见[积分任务与计划对应关系](docs/bili-enhancements.md#tv-授权与大会员剧集任务)。
- 「每日任务配置」新增 **UP 友好播放会话、专用收藏夹、配置 UP 投币扫描断点、B 站账号间等待**。
- 当前继续补齐 **漫画/直播失败判定、原页面执行摘要、5 分钟排行榜缓存、配置 UP 跨天增量扫描和每页摘要**。沿用原有开关与数据目录，不新增面板页面，不会因升级自动观看、收藏或投币；详见[增强与上游边界](docs/bili-enhancements.md)。
- 所有新增任务增强默认关闭，授权和设置界面不自动运行任务。原页面、调度、贴吧和真实失败判定保留。
- 不下载或解码完整视频，不保证有效播放统计或积分到账；未用真实账号执行回归。

开启步骤、备份和参考来源见 [可选增强说明](docs/bili-enhancements.md)。仍然使用云端发布包，停服备份整个 config/ 后升级，不在电脑或服务器上编译。

## 贴吧扫码登录

打开侧栏「贴吧 → 贴吧签到」，点击 **扫码登录**，使用已登录的百度 App 或贴吧 App 扫描页面中的二维码，并在手机上确认登录。确认后面板自动保存账号，不需要手动复制 BDUSS，也不需要填写百度密码。手机需要额外验证时，请在百度官方 App 中完成；面板不会代替你确认或绕过验证。

- 二维码约 5 分钟内有效，过期或取消后可以刷新；网络短暂中断会自动重试。
- 点击取消或在面板中离开贴吧页面会停止本次轮询；浏览器断开后，服务端会在会话回收或二维码过期时结束。不要把二维码、Cookie 或登录截图发给别人。
- 同一个 BDUSS 再次保存会更新原记录；百度重新签发 BDUSS 时可能新增记录，可在确认新账号可用后删除旧记录。
- 登录成功但保存失败时可以直接重试保存，不用重新扫码；签到正在运行时，请等结束后保存。
- **导入 Cookie** 入口仍然保留，至少需要 BDUSS；STOKEN 不是必填。扫码仅新增贴吧账号，不会自动启用任务或立即签到。添加后可点检测，并在「签到配置」中启用定时签到。

每个扫码会话的 Cookie 独立保存在服务端内存中，确认后写入原有的 SQLite 配置库；不会把登录 Cookie 返回到浏览器或写入扫码请求日志。不使用第三方扫码平台，也不会改变 BiliTool 的二维码登录。二维码接口属于百度网页登录接口，可能因接口变化、网络或账号验证暂时不可用；这种情况下仍可手动导入 Cookie。

## 贴吧签到结果怎么看

「贴吧签到」页面的 **今日签到** 卡片按 **北京时间（UTC+8）** 显示最近一次执行结果，手动签到和定时签到使用相同统计：

- **已确认签到** = 本次成功 + 此前已签。签到接口返回成功码 0 才计为本次成功；返回 160002 计为今日已经签到。任务已启动、HTTP 200 或失败数为 0 本身都不能证明签到成功。
- **签到失败**、**被屏蔽**分别统计，均不算成功；展开账号可查看每个吧的状态和失败原因。
- 登录失败、列表未取全或执行中断时会显示未完成/无法确认，不会把未知数量当作 0 个失败后报全绿。
- 结果和逐吧明细保存在原 SQLite 配置库中，刷新和重启后仍可查看，不保存账号 Cookie 到报告里。写入失败时页面会提示；升级时继续保留整个 config 目录。
- 昨天的记录不会显示为今天已完成，跨北京时间零点的执行会提示重新确认。重复运行以最近一次为准，不把同一个吧累加多次；同一个吧的不同账号分别计数。

这是本程序最近一次执行留下的结果，不是打开页面就实时查询贴吧，也不会追溯更新前的逐吧明细。修改账号或新关注贴吧后，请重新执行签到确认。历史运行摘要仍可在「计划与日志」查看。

## 下载安装包

先用 `uname -m` 确认服务器架构：

| 服务器输出 | 程序包 |
| --- | --- |
| x86_64 | bili-web-linux-x64.tar.gz |
| aarch64 / arm64 | bili-web-linux-arm64.tar.gz |

程序包自带 .NET 10 运行时，面向 glibc 系 Linux。系统仍需安装发行版提供的 ICU、OpenSSL、libstdc++ 等原生依赖。这两个包不适用于 Alpine/musl。不要下载 GitHub 自动附带的 Source code 源码压缩包来运行。

以下命令安装 x64 版；ARM64 服务器将两处 `linux-x64` 改为 `linux-arm64`：

```bash
mkdir -p ~/bili-web-download
cd ~/bili-web-download
curl -fLO https://github.com/wyyqdg/ok/releases/latest/download/bili-web-linux-x64.tar.gz
curl -fLO https://github.com/wyyqdg/ok/releases/latest/download/SHA256SUMS
grep 'bili-web-linux-x64.tar.gz$' SHA256SUMS | sha256sum -c -
mkdir web
tar -xzf bili-web-linux-x64.tar.gz -C web
cd web
mkdir -p config
ASPNETCORE_URLS=http://127.0.0.1:5080 TZ=Asia/Shanghai ./Ray.BiliBiliTool.Web
```

程序启动后，反向代理连接 `http://127.0.0.1:5080`。默认管理员凭据沿用 BiliTool，上线前修改密码。安装包的 `REVISION` 文件记录构建所用的源码提交。

## 长期运行与数据保留

推荐目录：

```text
/opt/bili-web/releases/<版本>/   每版程序，单独解压
/opt/bili-web/current           指向正在使用的版本
/var/lib/bili-web/config/       持久化配置、SQLite 数据库和任务状态
```

让每个版本目录的 `config` 都链接到同一个持久化目录，以免切换版本后账号丢失。旧项目默认数据库位于旧 Web 程序工作目录下的 `config/BiliBiliTool.db`；旧网关默认启动目录是 `bilitool/build/web`，也可能由 `BILI_APP_DIR` 指定。先核对正在运行的旧服务，不能把一个空数据库当成旧数据。

首次安装示例（在全新解压、尚未启动的 `web` 目录执行；已有数据按下面的升级流程迁移）：

```bash
id -u biliweb >/dev/null 2>&1 || sudo useradd --system --create-home --home-dir /var/lib/bili-web --shell /usr/sbin/nologin biliweb
sudo install -d -o biliweb -g biliweb -m 700 /var/lib/bili-web/config
sudo install -d /opt/bili-web/releases
version=$(cat REVISION)
sudo cp -a . "/opt/bili-web/releases/$version"
if [ -d "/opt/bili-web/releases/$version/config" ]; then
    sudo rmdir "/opt/bili-web/releases/$version/config" || exit 1
fi
sudo ln -s /var/lib/bili-web/config "/opt/bili-web/releases/$version/config"
sudo chown -R biliweb:biliweb "/opt/bili-web/releases/$version"
sudo ln -s "/opt/bili-web/releases/$version" /opt/bili-web/current
```

安装 [systemd 服务模板](deploy/bili-web.service) 到 `/etc/systemd/system/bili-web.service` 后：

```bash
sudo systemctl daemon-reload
sudo systemctl enable --now bili-web
sudo journalctl -u bili-web -n 100 --no-pager
```

已有用户升级时：先停止旧服务，备份整个旧 `config/`（包括可能存在的 SQLite WAL/SHM 文件），再把原数据复制到持久化目录并确认属主正确。新版本解压到新目录，建立同样的 config 链接，切换 current 后启动服务。不要覆盖或删除持久化目录；回滚前先停止服务，数据库迁移若改变结构，应同时恢复对应的备份。不要同时运行两个写入同一数据库的面板实例。

## 旧网关迁移及断线排查

旧 Node 网关 `app/server.js` 会在所有页面底部注入「签到总控」「贴吧签到」两个浮动按钮。它已经不在当前源码中，但删除文件或拉取代码不会停止服务器上已经运行的旧 Node 进程。部署新版时，必须停用原有网关服务/PM2 进程，并把站点的上游从旧网关端口改为 .NET 服务端口。保留原有 HTTPS 和访问认证设置。

BiliTool 使用 Blazor Server，页面操作需要持续的 WebSocket/SignalR 连接。「Rejoining the server…」说明连接中断，不能只通过隐藏提示框来解决。可能原因包括旧代理转发、WebSocket 未启用、代理超时或进程重启，需结合服务日志核对。Nginx 的站点 `server` 块内可以使用：

```nginx
location / {
    proxy_pass http://127.0.0.1:5080;
    proxy_http_version 1.1;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection "upgrade";
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_read_timeout 3600s;
    proxy_send_timeout 3600s;
    proxy_buffering off;
}
```

检查 Nginx 配置通过后重载，再刷新旧浏览器页面。不要继续转发到旧 Node 网关，也不要保留旧的 HTML 注入规则。上游面板中的首页、今日任务、账号管理、计划任务、管理员和原任务配置入口均保留；贴吧入口是 `/Tieba`，配置入口是 `/Configurations/TiebaTaskConfig`。

## 上游边界

GitHub 工作流下载固定官方源码，逐文件核对源码和原测试；五处明确的贴吧接入和两个 VIP 兼容文件保留精确规则。按需移植的增强另外列入 [.github/upstream-enhancements.json](.github/upstream-enhancements.json)，同时校验原文件与集成文件的 SHA-256，不放行整个目录。新增内容及未移植部分见 [增强边界](docs/bili-enhancements.md)。稍后再看清理属于官方上游，按上游保留。

贴吧独立实现参考 Sitoi/dailycheckin；其脚本检查/同步仅更新参考副本，不会执行下载的 Python 代码，也不替换 BiliTool。上游许可见 [BiliTool GPL-3.0](BiliBiliToolPro/LICENSE) 和 [dailycheckin MIT](BiliBiliToolPro/docs/licenses/Sitoi-dailycheckin-MIT.txt)。源码构建和其他上游使用说明见 [BiliBiliToolPro](BiliBiliToolPro/README.md)。
