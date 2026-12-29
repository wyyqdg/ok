# Docker deployment

The current container runs the Web panel. The panel has two main pages: **B 站** at `/` for Bilibili accounts and daily tasks, and **贴吧** at `/Tieba` for Tieba check-in. Account management, task settings, schedules, logs, and the administrator account open in place; there are no separate configuration pages. Only this one container is required; the old `app/` gateway is no longer part of the deployment.

> **Image note:** `ghcr.io/raywangqvq/bili_tool_web`, `zai7lou/bili_tool_web`, and the installer below belong to the upstream project. They do not include this repository's rebuilt panel or Tieba integration. To deploy this repository, build the image from its `Dockerfile` and substitute `bili_tool_web:local` for the image name in the examples.

## Prerequisites

Install Docker (and the Compose plugin if using Compose). On Debian/Ubuntu, install `curl` for the one-command installer:

```bash
apt-get update
apt-get install curl
```

## Build the image from this repository

Run this from the application root, the directory that contains `Dockerfile` and `Directory.Packages.props`:

```bash
docker build -t bili_tool_web:local .
```

The build needs network access to restore NuGet packages and pull the .NET 10 base images. Use `bili_tool_web:local` in the Docker Compose and `docker run` examples below.

## Option 1: installer script (upstream image)

The script attempts to install Docker if missing, downloads the upstream Compose sample into `bili_tool_web/`, and starts the upstream container (falling back to `docker run` if Compose is unavailable). It does not build this repository. Review a remote script before running it:

```bash
bash <(curl -sSL https://raw.githubusercontent.com/RayWangQvQ/BiliBiliToolPro/main/platforms/docker/install.sh)
```

## Option 2: Docker Compose

### Start

```bash
mkdir bili_tool_web && cd bili_tool_web
wget https://raw.githubusercontent.com/RayWangQvQ/BiliBiliToolPro/main/platforms/docker/sample/docker-compose.yml
# Change the image line to bili_tool_web:local when using the image built above.
docker compose up -d
docker logs -f bili_tool_web
```

The sample mounts `./Logs` and `./config` into the container and publishes port `22330` to container port `8080`. After the first run, the directory looks like:

```text
bili_tool_web/
├── Logs/
├── config/
│   └── BiliBiliTool.db
└── docker-compose.yml
```

### Other commands

`docker compose pull` only refreshes registry images; for `bili_tool_web:local`, rebuild the image instead.

```bash
docker compose up -d
docker compose stop
docker logs -f bili_tool_web
docker exec -it bili_tool_web /bin/bash
docker compose pull && docker compose up -d
```

## Option 3: direct Docker commands

### Start

```bash
mkdir bili_tool_web && cd bili_tool_web
docker run -d --name="bili_tool_web" \
    -p 22330:8080 \
    -e TZ=Asia/Shanghai \
    -v "$(pwd)/Logs:/app/Logs" \
    -v "$(pwd)/config:/app/config" \
    bili_tool_web:local
docker logs -f bili_tool_web
```

To use the upstream image instead, pull `ghcr.io/raywangqvq/bili_tool_web` and replace `bili_tool_web:local` with that image name.

### Data and upgrades

Bilibili and Tieba accounts are stored in `config/BiliBiliTool.db`; the Web panel does not read `config/cookies.json`. If an older installation has accounts only in that JSON file, add them again in the panel. The old file is not migrated or removed automatically.

Back up `config/` before upgrading. To update a source build, pull the repository, rebuild `bili_tool_web:local`, then recreate the container with the same volumes:

```bash
cd /path/to/BiliBiliToolPro
git pull
docker build -t bili_tool_web:local .
docker rm -f bili_tool_web
# Start a new container with the same -p and -v options as before.
```

### Container management

```bash
docker start bili_tool_web
docker stop bili_tool_web
docker restart bili_tool_web
docker rm bili_tool_web
docker exec -it bili_tool_web /bin/bash
```

### One-time update with Watchtower

Watchtower updates registry images; it does not rebuild `bili_tool_web:local`. For a source build, rebuild the image and recreate the container as described under **Data and upgrades**.

```bash
docker run --rm \
    -v /var/run/docker.sock:/var/run/docker.sock \
    containrrr/watchtower \
    --run-once --cleanup \
    bili_tool_web
```

## Sign in and add an account

Open the Web panel on port `22330`. The initial username is `admin` and the initial password is `BiliTool@2233`. Change the password under **账户菜单 → 管理员账户** after your first sign-in.

On **B 站**, choose **扫码登录** and scan the QR code with the Bilibili app. If an account is already configured, open **账号管理** first. Use **任务设置** for schedules and **计划与日志** to see upcoming runs and execution logs.

For Tieba, switch to **贴吧** and choose **添加账号**. Use **签到设置** to set the time and intervals. The two pages do not share account cookies.

## Upstream images

Published upstream images include [Docker Hub (`zai7lou/bili_tool_web`)](https://hub.docker.com/repository/docker/zai7lou/bili_tool_web) and [GitHub Container Registry (`bili_tool_web`)](https://github.com/RayWangQvQ/BiliBiliToolPro/pkgs/container/bili_tool_web). They contain the upstream panel, not this repository's B 站 and 贴吧 pages, and the upstream CI publishes under those names. To publish this repository's build, change the image names in `.github/workflows/publish-alpha-docker-images.yml` and `.github/workflows/publish-stable-release.yml` to your own registry and configure its credentials before enabling the workflows.

If GitHub downloads fail, check network access before choosing a proxy; third-party proxy availability varies.
