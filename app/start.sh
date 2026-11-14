#!/bin/bash
set -e

cd "$(dirname "$0")"
export TZ="${TZ:-Asia/Shanghai}"

exec node server.js
