# Podman deployment

Run the Web container with Podman instead of Docker. The panel has **B 站** (`/`) and **贴吧** (`/Tieba`) pages; account management, task settings, schedules, logs, and the administrator account open in place. Only this one container is required; the old `app/` gateway is no longer part of the deployment.

> **Image note:** The published images used in the examples below come from the upstream project and do not include this repository's rebuilt panel or Tieba integration. Build the image from this checkout and use `bili_tool_web:local` in the commands below.

## Prerequisites

Install [Podman](https://podman.io/) and check your setup:

```bash
podman -v
podman info
```

On systems that use a Podman machine, initialize and start it first:

```bash
podman machine init
podman machine start
podman info
```

Podman can coexist with Docker and uses similar commands. Create host directories before mounting them; do not assume Podman will create missing bind-mount directories.

## Build from this repository

Run this from the application root, the directory that contains `Dockerfile` and `Directory.Packages.props`:

```bash
podman build -t bili_tool_web:local .
```

The build needs network access to restore NuGet packages and pull the .NET 10 base images.

## Run the container

### Minimal example

This starts the container without publishing the Web port or persisting its data. Use the full example below for Web access and persistent account storage.

```bash
podman run -itd --name="bili_tool_web" bili_tool_web:local
podman logs -f bili_tool_web
```

### Full example

```bash
mkdir -p /bili_tool_web && cd /bili_tool_web
mkdir -p Logs config
podman run -itd --name="bili_tool_web" \
    -p 22330:8080 \
    -v "$(pwd)/Logs:/app/Logs" \
    -v "$(pwd)/config:/app/config" \
    -e DailyTaskConfig__Cron="0 0 15 * * ?" \
    -e LiveLotteryTaskConfig__Cron="0 0 22 * * ?" \
    -e UnfollowBatchedTaskConfig__Cron="0 0 6 1 * ?" \
    -e VipBigPointConfig__Cron="0 7 1 * * *" \
    -e DailyTaskConfig__NumberOfCoins="5" \
    bili_tool_web:local
podman logs -f bili_tool_web
```

The Web panel stores accounts in `config/BiliBiliTool.db` rather than reading `config/cookies.json`. Re-add accounts held only in an older JSON file through the panel; the file is not migrated or deleted automatically.

```bash
podman ps -a
podman exec -it bili_tool_web /bin/bash
```

## Sign in and add an account

For the full example, open the Web panel on port `22330`. The initial username is `admin` and the initial password is `BiliTool@2233`; change the password under **账户菜单 → 管理员账户** after your first sign-in.

On **B 站**, choose **扫码登录** and scan the QR code with the Bilibili app. If an account is already configured, open **账号管理** first. Use **任务设置** for schedules and **计划与日志** to see upcoming runs and execution logs.

For Tieba, switch to **贴吧** and choose **添加账号**. Use **签到设置** to set the time and intervals. The two pages do not share account cookies.

## Upstream image

The [published Docker Hub image (`zai7lou/bili_tool_web`)](https://hub.docker.com/repository/docker/zai7lou/bili_tool_web) belongs to the upstream project. It does not contain this repository's B 站 and 贴吧 pages. Use the local build described above, or publish your own image if the same build must run on multiple hosts.
