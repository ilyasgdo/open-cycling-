#!/usr/bin/env bash
cd "$(dirname "$0")"
exec bash ./host_server.sh "$@"
